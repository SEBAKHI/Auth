using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Passkeys.BeginPasskeyRegistration;
using Auth.Application.Features.Passkeys.Common;
using Auth.Application.Features.Passkeys.CompletePasskeyRegistration;
using Auth.Application.Features.Passkeys.SendPasskeyRegistrationEmailCode;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.Passkeys;

/// <summary>
/// S20 (PK7, PK14, T-A4, ARR-1049): adding a passkey. The session rule runs before anything is
/// minted, counted or written: a recent sign-in; one that proved a first factor; two factors
/// when the account already holds a qualifying one (FA2), except beside the passkey of an ordinary
/// account (OI-358 B, the table at the end); and, when it holds none or is that account, the code
/// emailed to its confirmed address, checked before the bind — so with email off a first
/// passkey is refused (REVIEW 150 F13). The challenge is spent before the response is checked,
/// the limit of ten is enforced by the insert, and the insert names the session the checks
/// accepted (REVIEW 150 F1).
/// </summary>
/// <remarks>
/// Deliberate breaks, each verified red: the <c>HasPrimary</c> step dropped from the gate; the
/// FA2 step dropped from the gate; the email-off refusal dropped from the gate (the pass-through
/// restored, F13); the session-ended outcome mapped to a stored passkey (F1). OI-280 PR B: the
/// gate's time check dropped; D-B3 dropped (a code beside a second-factor bit counted); the
/// setting read unclamped; the challenge spent before the code check. REVIEW 160 F1: the platform
/// authority check dropped from the gate. OI-358 B: the ease given to an account with the app, to one
/// with a platform permission, and with email off; the ease taken back; the code asked of a
/// two-factor session, and not asked of a password session.
/// </remarks>
public class RegisterPasskeyCommandHandlerTests
{
    private const string GeneratedHandle = "generated-handle";
    private const string Handle = "challenge-handle";
    private const string OptionsJson = "{\"challenge\":\"c2Vzc2lvbg\"}";
    private const string ResponseJson = "{\"id\":\"AQIDBA\"}";
    private const string EmailCode = "123456";
    private const string StoredHash = "stored-hash";
    private const string DeviceName = "Firefox on Linux";

    private static readonly Guid SessionId = Guid.NewGuid();
    private static readonly byte[] CredentialId = [1, 2, 3, 4];

    private static readonly QualifyingSecondFactors AppOnly = new(Totp: true, Passkey: false);
    private static readonly QualifyingSecondFactors PasskeyOnly = new(Totp: false, Passkey: true);
    private static readonly QualifyingSecondFactors AppAndPasskey = new(Totp: true, Passkey: true);

    private readonly Guid _userId = Guid.NewGuid();
    private readonly Mock<IReauthenticationGuard> _guard = new();
    private readonly Mock<ITwoFactorStateStore> _store = new();
    private readonly Mock<ITokenClaimsResolver> _claims = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IUserPasskeyRepository> _passkeys = new();
    private readonly Mock<IWebAuthnChallengeRepository> _challenges = new();
    private readonly Mock<IWebAuthnVerifier> _verifier = new();
    private readonly Mock<ISecureTokenGenerator> _tokens = new();
    private readonly Mock<ITwoFactorBindCodeRepository> _bindCodes = new();
    private readonly Mock<IOtpHasher> _otpHasher = new();
    private readonly Mock<IOtpGenerator> _otpGenerator = new();
    private readonly Mock<INotificationService> _notifications = new();
    private readonly Mock<IPublisher> _publisher = new();
    private readonly FakeCredentialHasher _hasher = new();

    // Email on, as a deployment runs: a first passkey needs the emailed code (F13).
    private readonly EmailSettings _email = new() { Enabled = true };

    // OI-280 PR B: the clock the gate measures a sign-in by code against (the system's until a
    // test moves it), and the setting it reads per request (5 minutes, as shipped).
    private readonly AdjustableTimeProvider _clock = new();
    private readonly PasskeySettings _passkeySettings = new();
    private readonly CapturingLogger<PasskeyRegistrationGate> _gateLog = new();
    private readonly List<string> _order = [];
    private readonly TwoFactorBindCode _liveCode;

    public RegisterPasskeyCommandHandlerTests()
    {
        // Stopped, so a second here is a second at the gate.
        _clock.Advance(TimeSpan.Zero);
        _users.Setup(r => r.GetByIdAsync(_userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateUser(id: _userId, email: "owner@example.com"));
        GivenSession(AuthenticationMethods.Password);
        GivenFactors(QualifyingSecondFactors.None);
        GivenPlatformPermissions();

        _passkeys.Setup(r => r.GetLiveAsync(_userId, PasskeyTestDoubles.RpId, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _passkeys.Setup(r => r.EnsureUserHandleAsync(_userId, It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, byte[] candidate, CancellationToken _) => candidate);
        _passkeys.Setup(r => r.TryCreateAsync(It.IsAny<UserPasskey>(), UserPasskey.MaxLivePerAccount, It.IsAny<Guid?>(), It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Callback(() => _order.Add("insert"))
            .ReturnsAsync(PasskeyInsertOutcome.Inserted);

        _tokens.Setup(t => t.Generate()).Returns(GeneratedHandle);
        _verifier.Setup(v => v.CreateRegistrationOptions(It.IsAny<PasskeyRelyingParty>(), It.IsAny<PasskeyRegistrationSubject>(), It.IsAny<IReadOnlyList<byte[]>>()))
            .Returns(OptionsJson);
        _challenges.Setup(c => c.TryConsumeRegistrationAsync(It.IsAny<CredentialHashCandidates>(), _userId, It.IsAny<CancellationToken>()))
            .Callback(() => _order.Add("consume"))
            .ReturnsAsync(OptionsJson);
        _verifier.Setup(v => v.VerifyRegistrationAsync(It.IsAny<PasskeyRelyingParty>(), OptionsJson, ResponseJson, It.IsAny<CancellationToken>()))
            .Callback(() => _order.Add("verify"))
            .ReturnsAsync(new VerifiedPasskeyCredential(CredentialId, [5, 6], 0, IsBackupEligible: true, IsBackedUp: false));

        _otpGenerator.Setup(g => g.GenerateNumericOtp(It.IsAny<int>())).Returns("654321");
        _otpHasher.Setup(h => h.Hash(It.IsAny<string>(), It.IsAny<string>())).Returns("fresh-hash");
        _notifications.Setup(n => n.SendAsync(It.IsAny<Auth.Application.Notifications.NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<Success>)Result.Success);

        _liveCode = GivenLiveCode();
    }

    // ── The session rule (begin; the same gate runs at verify and at the send) ──

    [Fact]
    public async Task Begin_WithAPasswordSession_AndNoFactor_OffersOptions_AndStoresOnlyTheHandlesFingerprint()
    {
        var started = await Begin().Handle(BeginCommand(), CancellationToken.None);

        started.IsError.Should().BeFalse();
        started.Value.OptionsJson.Should().Be(OptionsJson);
        started.Value.ChallengeHandle.Should().Be(GeneratedHandle);
        started.Value.EmailCodeRequired.Should().BeTrue("a first qualifying factor needs the emailed code (ARR-1049)");
        _challenges.Verify(c => c.CreateAsync(
            It.Is<WebAuthnChallenge>(challenge =>
                challenge.UserId == _userId
                && challenge.Purpose == WebAuthnChallengePurpose.Registration
                && challenge.HandleHash == _hasher.Of(GeneratedHandle)
                && challenge.HandleHash != GeneratedHandle
                && challenge.OptionsJson == OptionsJson
                && challenge.ExpiresAt == challenge.CreatedAt + WebAuthnChallenge.Lifetime),
            It.IsAny<CancellationToken>()), Times.Once);
        _hasher.Hashed.Should().Contain((CredentialPurpose.WebAuthnChallenge, GeneratedHandle));
    }

    [Fact]
    public async Task Begin_PasswordAccountSignedInByEmailedCode_IsAskedToSignInAgain_WithNothingWritten()
    {
        // T-A4 (D-215-1, REVIEW 110 F5): the code proved the mailbox only.
        GivenSession(AuthenticationMethods.EmailCode);

        var started = await Begin().Handle(BeginCommand(), CancellationToken.None);

        started.FirstError.Code.Should().Be(AuthErrors.ReauthenticationRequired.Code);
        _passkeys.Verify(r => r.EnsureUserHandleAsync(It.IsAny<Guid>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Never);
        _challenges.Verify(c => c.CreateAsync(It.IsAny<WebAuthnChallenge>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Begin_PasswordlessAccountsEmailedCode_IsItsFirstFactor_AndIsAllowed()
    {
        // D-S20-2 (a): nothing removes its address, so a passkey is never its only way in.
        GivenSession(AuthenticationMethods.EmailCode.With(AuthenticationMethods.EmailCodeFirstFactor));

        (await Begin().Handle(BeginCommand(), CancellationToken.None)).IsError.Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(FactorsThatNeedTwo))]
    public async Task Begin_BesideAQualifyingFactor_WithoutATwoFactorSession_IsRefused(QualifyingSecondFactors factors)
    {
        GivenFactors(factors);

        var started = await Begin().Handle(BeginCommand(), CancellationToken.None);

        started.FirstError.Code.Should().Be(AuthErrors.ReauthenticationRequired.Code, "a further factor needs the proof the account already has (FA11 (11-2))");
        _challenges.Verify(c => c.CreateAsync(It.IsAny<WebAuthnChallenge>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    public static TheoryData<QualifyingSecondFactors> FactorsThatNeedTwo => new() { AppOnly, AppAndPasskey };

    [Fact]
    public async Task Begin_BesideAQualifyingFactor_FromATwoFactorSession_AsksNoEmailedCode()
    {
        GivenFactors(AppOnly);
        GivenSession(AuthenticationMethods.Password.With(AuthenticationMethods.Totp));

        var started = await Begin().Handle(BeginCommand(), CancellationToken.None);

        started.IsError.Should().BeFalse();
        started.Value.EmailCodeRequired.Should().BeFalse("the two-factor session is the proof of a further factor");
    }

    [Fact]
    public async Task Begin_WithoutARecentSignIn_IsRefusedFirst()
    {
        _guard.Setup(g => g.EnsureRecentSignInAsync(_userId, SessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AuthErrors.ReauthenticationRequired);

        var started = await Begin().Handle(BeginCommand(), CancellationToken.None);

        started.FirstError.Code.Should().Be(AuthErrors.ReauthenticationRequired.Code);
        _store.Verify(s => s.GetQualifyingFactorsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Begin_WhilePasskeysAreOff_IsRefused_BeforeTheSessionIsRead()
    {
        var started = await Begin(PasskeyTestDoubles.Feature(enabled: false)).Handle(BeginCommand(), CancellationToken.None);

        started.FirstError.Code.Should().Be(PasskeyErrors.VerificationFailed.Code);
        _guard.Verify(g => g.EnsureRecentSignInAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── Email off: a passkey is never an account's first factor (REVIEW 150 F13, D-150-3 (c)) ──

    [Fact]
    public async Task Begin_EmailOff_NoFactor_IsRefused_BeforeAnythingIsReadMintedOrWritten()
    {
        _email.Enabled = false;

        var started = await Begin().Handle(BeginCommand(), CancellationToken.None);

        started.FirstError.Code.Should().Be(PasskeyErrors.EmailRequired.Code,
            "with no code to send, a passkey bound from a password sign-in alone would be a door nobody is told of");
        started.FirstError.Type.Should().Be(ErrorType.Conflict);
        _passkeys.Verify(r => r.GetLiveAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _passkeys.Verify(r => r.EnsureUserHandleAsync(It.IsAny<Guid>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Never);
        _challenges.Verify(c => c.CreateAsync(It.IsAny<WebAuthnChallenge>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Complete_EmailOff_NoFactor_IsRefused_WithNothingSpent()
    {
        _email.Enabled = false;

        var created = await Complete().Handle(CompleteCommand(emailCode: null), CancellationToken.None);

        created.FirstError.Code.Should().Be(PasskeyErrors.EmailRequired.Code);
        _bindCodes.Verify(r => r.TryReserveAttemptAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        _challenges.Verify(c => c.TryConsumeRegistrationAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        AssertNothingStored();
    }

    [Fact]
    public async Task EmailSwitchedOff_BetweenOptionsAndVerify_LetsNothingThrough()
    {
        // The options were offered while email was on, and the code asked for; then an
        // administrator switches email off. The gate decides again at verify.
        var started = await Begin().Handle(BeginCommand(), CancellationToken.None);
        started.Value.EmailCodeRequired.Should().BeTrue();

        _email.Enabled = false;
        var withoutCode = await Complete().Handle(CompleteCommand(emailCode: null), CancellationToken.None);
        var withCode = await Complete().Handle(CompleteCommand(emailCode: EmailCode), CancellationToken.None);

        withoutCode.FirstError.Code.Should().Be(PasskeyErrors.EmailRequired.Code);
        withCode.FirstError.Code.Should().Be(PasskeyErrors.EmailRequired.Code, "a code sent before the switch-off binds nothing after it");
        _challenges.Verify(c => c.TryConsumeRegistrationAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        AssertNothingStored();
    }

    [Fact]
    public async Task EmailOff_WithTheApp_APasskeyIsAddedFromATwoFactorSession_WithNoCode()
    {
        // The way in while email is off: the app first (RV-P8-4), then a passkey.
        _email.Enabled = false;
        GivenFactors(AppOnly);
        GivenSession(AuthenticationMethods.Password.With(AuthenticationMethods.Totp));

        var started = await Begin().Handle(BeginCommand(), CancellationToken.None);
        var created = await Complete().Handle(CompleteCommand(emailCode: null), CancellationToken.None);

        started.IsError.Should().BeFalse();
        started.Value.EmailCodeRequired.Should().BeFalse();
        created.IsError.Should().BeFalse();
        _passkeys.Verify(r => r.TryCreateAsync(It.IsAny<UserPasskey>(), UserPasskey.MaxLivePerAccount, null, SessionId, true, CancellationToken.None), Times.Once,
            "with email off the insert decides again that another factor remains (REVIEW-FIXES 150 F19)");
    }

    /// <summary>
    /// REVIEW-FIXES 150 F19: the app switched off between the gate and the write leaves nothing
    /// stored. The insert itself finds no other factor, and the registration is refused as a
    /// first passkey with email off.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the gate's flag not passed to the insert (false).</remarks>
    [Fact]
    public async Task EmailOff_TheAppSwitchedOffBeforeTheWrite_StoresNothing_AndIsRefusedAsAFirstPasskey()
    {
        _email.Enabled = false;
        GivenFactors(AppOnly);
        GivenSession(AuthenticationMethods.Password.With(AuthenticationMethods.Totp));
        _passkeys.Setup(r => r.TryCreateAsync(It.IsAny<UserPasskey>(), UserPasskey.MaxLivePerAccount, It.IsAny<Guid?>(), It.IsAny<Guid>(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(PasskeyInsertOutcome.AnotherFactorRequired);

        await Begin().Handle(BeginCommand(), CancellationToken.None);
        var created = await Complete().Handle(CompleteCommand(emailCode: null), CancellationToken.None);

        created.IsError.Should().BeTrue();
        created.FirstError.Code.Should().Be(PasskeyErrors.EmailRequired.Code);
    }

    [Fact]
    public async Task Send_EmailOff_NoFactor_IsRefused_AndMintsNone()
    {
        _email.Enabled = false;

        var sent = await Send().Handle(SendCommand(), CancellationToken.None);

        sent.FirstError.Code.Should().Be(PasskeyErrors.EmailRequired.Code);
        _challenges.Verify(c => c.HasLiveRegistrationAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _bindCodes.Verify(r => r.CreateAsync(It.IsAny<TwoFactorBindCode>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── Begin: the limit, the handle, the exclusions ──

    [Fact]
    public async Task Begin_WithTenLivePasskeys_IsRefused_WithTheLimit()
    {
        var ten = Enumerable.Range(0, UserPasskey.MaxLivePerAccount)
            .Select(_ => PasskeyTestDoubles.Live(_userId, DateTime.UtcNow.AddDays(-10)))
            .ToList();
        _passkeys.Setup(r => r.GetLiveAsync(_userId, PasskeyTestDoubles.RpId, It.IsAny<CancellationToken>())).ReturnsAsync(ten);

        var started = await Begin().Handle(BeginCommand(), CancellationToken.None);

        started.FirstError.Code.Should().Be(PasskeyErrors.LimitReached.Code);
        _challenges.Verify(c => c.CreateAsync(It.IsAny<WebAuthnChallenge>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Begin_OffersTheStoredUserHandle_AndExcludesTheLivePasskeys()
    {
        byte[] stored = [.. Enumerable.Repeat((byte)7, 64)];
        var live = new List<UserPasskey>
        {
            PasskeyTestDoubles.Live(_userId, DateTime.UtcNow.AddDays(-3), "Phone"),
            PasskeyTestDoubles.Live(_userId, DateTime.UtcNow.AddDays(-2), "Laptop"),
        };
        byte[]? candidate = null;
        _passkeys.Setup(r => r.GetLiveAsync(_userId, PasskeyTestDoubles.RpId, It.IsAny<CancellationToken>())).ReturnsAsync(live);
        _passkeys.Setup(r => r.EnsureUserHandleAsync(_userId, It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, byte[] offered, CancellationToken _) => candidate = offered)
            .ReturnsAsync(stored);

        await Begin().Handle(BeginCommand(), CancellationToken.None);

        candidate.Should().HaveCount(64, "a random handle of 64 bytes, kept only if the account has none (PK17)");
        _verifier.Verify(v => v.CreateRegistrationOptions(
            It.Is<PasskeyRelyingParty>(rp => rp.RpId == PasskeyTestDoubles.RpId),
            It.Is<PasskeyRegistrationSubject>(subject => subject.UserHandle.SequenceEqual(stored) && subject.Name == "owner@example.com"),
            It.Is<IReadOnlyList<byte[]>>(excluded => excluded.Count == 2
                && excluded[0].SequenceEqual(live[0].CredentialId) && excluded[1].SequenceEqual(live[1].CredentialId))), Times.Once);
    }

    // ── Verify ──

    [Fact]
    public async Task Complete_SpendsTheChallengeBeforeChecking_StoresThePasskey_AndPublishesTheEvent()
    {
        var created = await Complete().Handle(CompleteCommand(), CancellationToken.None);

        created.IsError.Should().BeFalse();
        created.Value.Name.Should().Be("Laptop");
        _order.Should().Equal("consume", "verify", "insert");
        _hasher.Looked.Should().Contain((CredentialPurpose.WebAuthnChallenge, Handle));
        _passkeys.Verify(r => r.TryCreateAsync(
            It.Is<UserPasskey>(passkey => passkey.UserId == _userId
                && passkey.RpId == PasskeyTestDoubles.RpId
                && passkey.IsUserVerified
                && passkey.CredentialId.SequenceEqual(CredentialId)
                && passkey.Name == "Laptop"),
            UserPasskey.MaxLivePerAccount, _liveCode.Id, SessionId, It.IsAny<bool>(), CancellationToken.None), Times.Once,
            "the row names the session the checks accepted, and the emailed code is spent with it");
        _publisher.Verify(p => p.Publish(
            It.Is<PasskeyRegisteredEvent>(e => e.UserId == _userId && e.RegisteredBy == _userId && e.Name == "Laptop"
                && e.Email == "owner@example.com" && e.DeviceName == DeviceName),
            CancellationToken.None), Times.Once);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData(Handle, true)]
    public async Task Complete_WithNoChallengeCookie_OrTwo_IsRefused_WithNothingSpent(string? handle, bool repeated)
    {
        // Two cookies: one may be a sibling host's plant (ARR-0687).
        var created = await Complete().Handle(CompleteCommand(handle: handle, repeated: repeated), CancellationToken.None);

        created.FirstError.Code.Should().Be(PasskeyErrors.VerificationFailed.Code);
        _challenges.Verify(c => c.TryConsumeRegistrationAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _guard.Verify(g => g.EnsureRecentSignInAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Complete_AResponseThatDoesNotVerify_SpendsTheChallenge_AndStoresNothing()
    {
        _verifier.Setup(v => v.VerifyRegistrationAsync(It.IsAny<PasskeyRelyingParty>(), OptionsJson, ResponseJson, It.IsAny<CancellationToken>()))
            .ReturnsAsync(PasskeyErrors.VerificationFailed);

        var created = await Complete().Handle(CompleteCommand(), CancellationToken.None);

        created.FirstError.Code.Should().Be(PasskeyErrors.VerificationFailed.Code);
        _challenges.Verify(c => c.TryConsumeRegistrationAsync(It.IsAny<CredentialHashCandidates>(), _userId, It.IsAny<CancellationToken>()), Times.Once);
        AssertNothingStored();
    }

    [Fact]
    public async Task Complete_WithoutALiveChallenge_IsRefused_WithoutCheckingTheResponse()
    {
        _challenges.Setup(c => c.TryConsumeRegistrationAsync(It.IsAny<CredentialHashCandidates>(), _userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        var created = await Complete().Handle(CompleteCommand(), CancellationToken.None);

        created.FirstError.Code.Should().Be(PasskeyErrors.VerificationFailed.Code);
        _verifier.Verify(v => v.VerifyRegistrationAsync(It.IsAny<PasskeyRelyingParty>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        AssertNothingStored();
    }

    [Fact]
    public async Task Complete_BesideAQualifyingFactor_WithoutATwoFactorSession_IsRefused_WithNothingSpent()
    {
        GivenFactors(AppOnly);

        var created = await Complete().Handle(CompleteCommand(), CancellationToken.None);

        created.FirstError.Code.Should().Be(AuthErrors.ReauthenticationRequired.Code);
        _challenges.Verify(c => c.TryConsumeRegistrationAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Complete_EmailOn_NoFactor_WithoutTheCode_AsksForIt_WithNothingSpent()
    {
        var created = await Complete().Handle(CompleteCommand(emailCode: null), CancellationToken.None);

        created.FirstError.Code.Should().Be(TwoFactorErrors.EmailCodeRequired.Code);
        _bindCodes.Verify(r => r.TryReserveAttemptAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        _challenges.Verify(c => c.TryConsumeRegistrationAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Complete_EmailOn_NoFactor_AWrongCode_IsRefused_BeforeTheChallengeIsSpent()
    {
        var created = await Complete().Handle(CompleteCommand(emailCode: "000000"), CancellationToken.None);

        created.FirstError.Code.Should().Be(TwoFactorErrors.EmailCodeInvalid.Code);
        _bindCodes.Verify(r => r.TryReserveAttemptAsync(_liveCode.Id, TwoFactorBindCode.MaxAttempts, It.IsAny<CancellationToken>()), Times.Once,
            "the attempt is counted before the code is checked");
        _challenges.Verify(c => c.TryConsumeRegistrationAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        AssertNothingStored();
    }

    [Fact]
    public async Task Complete_EmailOn_NoFactor_TheRightCode_IsSpentByTheInsertsTransaction()
    {
        var created = await Complete().Handle(CompleteCommand(emailCode: EmailCode), CancellationToken.None);

        created.IsError.Should().BeFalse();
        _passkeys.Verify(r => r.TryCreateAsync(It.IsAny<UserPasskey>(), UserPasskey.MaxLivePerAccount, _liveCode.Id, SessionId, false, CancellationToken.None), Times.Once,
            "with email on the emailed code proves the mailbox, so no other factor is required");
    }

    [Fact]
    public async Task Complete_TheCodeSpentByAnotherRequest_IsRefused_WithNoEvent()
    {
        GivenInsertOutcome(PasskeyInsertOutcome.BindCodeLost);

        var created = await Complete().Handle(CompleteCommand(emailCode: EmailCode), CancellationToken.None);

        created.FirstError.Code.Should().Be(TwoFactorErrors.EmailCodeInvalid.Code);
        _publisher.Verify(p => p.Publish(It.IsAny<PasskeyRegisteredEvent>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// REVIEW 150 F1: a password change, a reset or a lock ended the session while the
    /// registration was in flight. The insert stored nothing and left the code unspent; the
    /// caller is asked to sign in again, and no event says a passkey was added.
    /// </summary>
    [Fact]
    public async Task Complete_TheSessionEndedBeforeTheRowWasWritten_IsAskedToSignInAgain_WithNoEvent()
    {
        GivenInsertOutcome(PasskeyInsertOutcome.SessionEnded);

        var created = await Complete().Handle(CompleteCommand(), CancellationToken.None);

        created.IsError.Should().BeTrue("nothing was stored");
        created.FirstError.Code.Should().Be(AuthErrors.ReauthenticationRequired.Code);
        _publisher.Verify(p => p.Publish(It.IsAny<PasskeyRegisteredEvent>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(PasskeyInsertOutcome.LimitReached, "Passkey.LimitReached")]
    [InlineData(PasskeyInsertOutcome.DuplicateCredential, "Passkey.VerificationFailed")]
    public async Task Complete_AnInsertThatLoses_IsRefused_WithNoEvent(PasskeyInsertOutcome outcome, string code)
    {
        // The eleventh: two registrations racing for the tenth place, one is refused by the insert.
        GivenInsertOutcome(outcome);

        var created = await Complete().Handle(CompleteCommand(), CancellationToken.None);

        created.FirstError.Code.Should().Be(code);
        _publisher.Verify(p => p.Publish(It.IsAny<PasskeyRegisteredEvent>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Complete_SixtyFourEmoji_AreANameAndSixtyFiveAreNot()
    {
        var sixtyFour = string.Concat(Enumerable.Repeat("😀", 64));
        var sixtyFive = sixtyFour + "😀";

        (await Complete().Handle(CompleteCommand(name: sixtyFour), CancellationToken.None)).Value.Name.Should().Be(sixtyFour);
        (await Complete().Handle(CompleteCommand(name: sixtyFive), CancellationToken.None)).FirstError.Code
            .Should().Be(PasskeyErrors.NameTooLong.Code);

        var validator = new CompletePasskeyRegistrationCommandValidator();
        validator.Validate(CompleteCommand(name: sixtyFour)).IsValid.Should().BeTrue("64 code points, 128 UTF-16 units (T-A8)");
        validator.Validate(CompleteCommand(name: sixtyFive)).Errors.Should().ContainSingle()
            .Which.ErrorCode.Should().Be(PasskeyErrors.NameTooLong.Code);
    }

    // ── The emailed code's send step (T-A6) ──

    [Fact]
    public async Task Send_BesideAQualifyingFactor_FromATwoFactorSession_SaysNoCodeIsNeeded()
    {
        GivenFactors(AppOnly);
        GivenSession(AuthenticationMethods.Password.With(AuthenticationMethods.Totp));

        var sent = await Send().Handle(SendCommand(), CancellationToken.None);

        sent.Value.EmailCodeRequired.Should().BeFalse();
        _bindCodes.Verify(r => r.CreateAsync(It.IsAny<TwoFactorBindCode>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Send_EmailOn_WithoutAStartedRegistration_IsRefused_AndMintsNone()
    {
        // As the app's sender mints only while its setup is pending (Fact 7).
        var sent = await Send().Handle(SendCommand(), CancellationToken.None);

        sent.FirstError.Code.Should().Be(TwoFactorErrors.SetupRequired.Code);
        _bindCodes.Verify(r => r.CreateAsync(It.IsAny<TwoFactorBindCode>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Send_EmailOn_DuringARegistration_EmailsTheCode_ToTheConfirmedAddress_WordedForAPasskey()
    {
        _challenges.Setup(c => c.HasLiveRegistrationAsync(_userId, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var sent = await Send().Handle(SendCommand(), CancellationToken.None);

        sent.IsError.Should().BeFalse();
        sent.Value.EmailCodeRequired.Should().BeTrue();
        sent.Value.SentTo.Should().NotBe("owner@example.com", "the address is masked");
        _bindCodes.Verify(r => r.CreateAsync(It.Is<TwoFactorBindCode>(code => code.UserId == _userId), It.IsAny<CancellationToken>()), Times.Once);
        _notifications.Verify(n => n.SendAsync(
            It.Is<Auth.Application.Notifications.NotificationRequest>(request => request.TypeCode == NotificationTypeCodes.TwoFactorBindCode
                && request.RecipientAddress == "owner@example.com"
                && Equals(request.Variables["Factor"], BindCodeFactors.Passkey)),
            It.IsAny<CancellationToken>()), Times.Once,
            "REVIEW 150 F11: the email says the code lets a device sign in without the password");
    }

    [Fact]
    public async Task Send_FromAPasswordAccountsEmailedCodeSession_IsRefused()
    {
        GivenSession(AuthenticationMethods.EmailCode);

        var sent = await Send().Handle(SendCommand(), CancellationToken.None);

        sent.FirstError.Code.Should().Be(AuthErrors.ReauthenticationRequired.Code);
    }

    // ── The mailbox proof of a sign-in by code (OI-280 PR B: T-B3, T-B4, T-B5; D-S20-14, D-S20-21) ──
    //
    // A first passkey asks for no second emailed code while the session's last proof was the
    // emailed code, within Passkeys:CodeSignInProofMinutes (5, as shipped); every other step of the
    // gate is as before. The guard is mocked here, so the session's age stands for itself; the
    // window's own limit is shown with the real guard below.

    private static readonly AuthenticationMethods PasswordlessCode =
        AuthenticationMethods.ForEmailCodeSignIn(accountHasPassword: false);

    /// <summary>A password account signed in by code, after the window took its password.</summary>
    private static readonly AuthenticationMethods CodeThenPassword =
        AuthenticationMethods.ForEmailCodeSignIn(accountHasPassword: true).With(AuthenticationMethods.Password);

    [Fact]
    public async Task Begin_PasswordAccountSignedInByCode_WithItsPasswordGivenInTheWindow_AsksNoSecondCode()
    {
        // D-S20-14: the code proved the mailbox moments ago, and the window took the password.
        GivenSession(CodeThenPassword, TimeSpan.FromMinutes(1));

        var started = await Begin().Handle(BeginCommand(), CancellationToken.None);

        started.IsError.Should().BeFalse();
        started.Value.EmailCodeRequired.Should().BeFalse();
    }

    [Fact]
    public async Task Begin_PasswordAccountSignedInByCode_BeforeItsPassword_IsStillAskedForIt()
    {
        // The first-factor step stays (T-B3): the code alone proved the mailbox, not the person.
        GivenSession(AuthenticationMethods.ForEmailCodeSignIn(accountHasPassword: true), TimeSpan.FromSeconds(10));

        var started = await Begin().Handle(BeginCommand(), CancellationToken.None);

        started.FirstError.Code.Should().Be(AuthErrors.ReauthenticationRequired.Code);
    }

    [Fact]
    public async Task Begin_PasswordlessAccountSignedInByCode_GoesStraightToTheDevice()
    {
        GivenSession(PasswordlessCode, TimeSpan.FromMinutes(4));

        (await Begin().Handle(BeginCommand(), CancellationToken.None)).Value.EmailCodeRequired.Should().BeFalse();
    }

    [Fact]
    public async Task Begin_AnEmailedCodeGivenInTheWindow_LongAfterTheSignIn_CountsAtItsOwnTime()
    {
        // Row 366: the window's code, two minutes ago, on a session whose sign-in is past the
        // window: the real guard dates the proof at its own time, so the code counts. One code, not two.
        var guard = RealGuard(
            windowMinutes: 10,
            TimeSpan.FromMinutes(30),
            AuthenticationMethods.Password,
            lastProof: (PasswordlessCode, TimeSpan.FromMinutes(2)));

        (await Begin(guard: guard).Handle(BeginCommand(), CancellationToken.None)).Value.EmailCodeRequired.Should().BeFalse();
    }

    [Fact]
    public async Task Begin_APasswordSessionWhoseSecondStepWasTheEmailedCode_AsksNoThirdCode()
    {
        // Q3 (a), D-280B-1: a password and its emailed second step, at the sign-in (S24) or both in
        // the window, are the same two bits; the registration asks no code of its own. A
        // non-administrator's: the administrators' case is below (REVIEW 160 F1).
        GivenSession(AuthenticationMethods.Password.With(AuthenticationMethods.EmailCode), TimeSpan.FromMinutes(2));

        (await Begin().Handle(BeginCommand(), CancellationToken.None)).Value.EmailCodeRequired.Should().BeFalse();
    }

    [Fact]
    public async Task Begin_OneMinutePastTheTime_InsideTheWindow_AsksForTheCode_AsBefore()
    {
        GivenSession(PasswordlessCode, TimeSpan.FromMinutes(6));

        (await Begin().Handle(BeginCommand(), CancellationToken.None)).Value.EmailCodeRequired.Should().BeTrue();
    }

    [Fact]
    public async Task Begin_APasswordSignInWithNoSecondFactor_StillAsksForTheCode()
    {
        // Its mailbox is not proved: a password says nothing about it.
        GivenSession(AuthenticationMethods.Password, TimeSpan.FromSeconds(5));

        (await Begin().Handle(BeginCommand(), CancellationToken.None)).Value.EmailCodeRequired.Should().BeTrue();
    }

    [Fact]
    public async Task Begin_ACodeFirstTwoStepSession_WhoseFactorWasRemovedSince_IsAskedForAFreshCode()
    {
        // D-B3: such a code was proved when the challenge opened, up to five minutes before the
        // session began; the account had a factor then, and now has none.
        GivenSession(PasswordlessCode.With(AuthenticationMethods.Totp), TimeSpan.FromSeconds(30));

        (await Begin().Handle(BeginCommand(), CancellationToken.None)).Value.EmailCodeRequired.Should().BeTrue();
    }

    [Theory]
    [InlineData(0, 50, false)]
    [InlineData(0, 70, true)]
    [InlineData(-3, 50, false)]
    [InlineData(99, 14 * 60, false)]
    [InlineData(99, 16 * 60, true)]
    public async Task Begin_NoStoredValue_SwitchesTheCodeOff_OrStretchesTheTimePastFifteenMinutes(
        int stored, int provedSecondsAgo, bool codeAsked)
    {
        // Read inside 1–15: a stored 0 or less is one minute, 99 is fifteen.
        _passkeySettings.CodeSignInProofMinutes = stored;
        GivenSession(PasswordlessCode, TimeSpan.FromSeconds(provedSecondsAgo));

        (await Begin().Handle(BeginCommand(), CancellationToken.None)).Value.EmailCodeRequired.Should().Be(codeAsked);
    }

    [Fact]
    public async Task Begin_ReadsTheTimePerRequest()
    {
        GivenSession(PasswordlessCode, TimeSpan.FromMinutes(8));
        (await Begin().Handle(BeginCommand(), CancellationToken.None)).Value.EmailCodeRequired.Should().BeTrue();

        _passkeySettings.CodeSignInProofMinutes = 10;

        (await Begin().Handle(BeginCommand(), CancellationToken.None)).Value.EmailCodeRequired.Should().BeFalse();
    }

    [Fact]
    public async Task Begin_EmailOff_NoFactor_IsStillRefused_HoweverRecentTheCode()
    {
        _email.Enabled = false;
        GivenSession(PasswordlessCode, TimeSpan.FromSeconds(5));

        (await Begin().Handle(BeginCommand(), CancellationToken.None)).FirstError.Code
            .Should().Be(PasskeyErrors.EmailRequired.Code);
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(7, null)]
    public async Task Begin_ATimeOfFifteen_UnderAWindowOfFive_ActsAsFive(int signedInMinutesAgo, bool? codeAsked)
    {
        // The window is the outer limit (D-S20-21): the real guard, with a window of five, in front
        // of a time of fifteen. Seven minutes after a sign-in by code it asks to sign in again.
        _passkeySettings.CodeSignInProofMinutes = 15;
        var guard = RealGuard(windowMinutes: 5, TimeSpan.FromMinutes(signedInMinutesAgo), PasswordlessCode);

        var started = await Begin(guard: guard).Handle(BeginCommand(), CancellationToken.None);

        if (codeAsked is { } asked)
        {
            started.Value.EmailCodeRequired.Should().Be(asked);
        }
        else
        {
            started.FirstError.Code.Should().Be(AuthErrors.ReauthenticationRequired.Code);
        }
    }

    [Fact]
    public async Task Complete_WithinTheTime_BindsWithNoCode()
    {
        GivenSession(PasswordlessCode, TimeSpan.FromMinutes(1));

        var created = await Complete().Handle(CompleteCommand(emailCode: null), CancellationToken.None);

        created.IsError.Should().BeFalse();
        _bindCodes.Verify(r => r.TryReserveAttemptAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        _passkeys.Verify(r => r.TryCreateAsync(It.IsAny<UserPasskey>(), UserPasskey.MaxLivePerAccount, null, SessionId, false, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task TheTimeRunningOutBetweenOptionsAndVerify_AsksForTheCodeAtVerify_WithTheChallengeLive_ThenTheSameResponseBinds()
    {
        // T-B5, D-B4: verify decides, because the gate runs there again. The options a second inside
        // the time ask for no code; verify a second past it asks for one before anything is spent;
        // the same response with the right code then binds the passkey.
        GivenSession(PasswordlessCode, TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        (await Begin().Handle(BeginCommand(), CancellationToken.None)).Value.EmailCodeRequired.Should().BeFalse();

        _clock.Advance(TimeSpan.FromSeconds(2));
        var first = await Complete().Handle(CompleteCommand(emailCode: null), CancellationToken.None);

        first.FirstError.Code.Should().Be(TwoFactorErrors.EmailCodeRequired.Code);
        _challenges.Verify(c => c.TryConsumeRegistrationAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never,
            "the challenge still lives, so the same response can be sent again with the code");
        _bindCodes.Verify(r => r.TryReserveAttemptAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);

        var second = await Complete().Handle(CompleteCommand(emailCode: EmailCode), CancellationToken.None);

        second.IsError.Should().BeFalse();
        _order.Should().Equal("consume", "verify", "insert");
        _passkeys.Verify(r => r.TryCreateAsync(It.IsAny<UserPasskey>(), UserPasskey.MaxLivePerAccount, _liveCode.Id, SessionId, false, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task TheExemption_WritesOneInformationLine_WithTheUserId_AndNoAddress()
    {
        // V-B6 (PK16): the user id, never the address.
        GivenSession(PasswordlessCode, TimeSpan.FromMinutes(1));

        await Begin().Handle(BeginCommand(), CancellationToken.None);

        var line = _gateLog.Entries.Should().ContainSingle().Which;
        line.Level.Should().Be(LogLevel.Information);
        line.Values.Should().Equal(_userId.ToString());
        line.Message.Should().NotContain("@").And.NotContain("owner");
    }

    [Fact]
    public async Task NoExemption_WritesNoLine()
    {
        GivenSession(PasswordlessCode, TimeSpan.FromMinutes(6));

        await Begin().Handle(BeginCommand(), CancellationToken.None);

        _gateLog.Entries.Should().BeEmpty();
    }

    // ── REVIEW 160 F1, D-160-1 (a): no exemption for an account that administers the platform ──
    // An emailed code never qualifies, so a first passkey would be its only qualifying factor: full
    // platform authority at the next sign-in, and the password door shut to the real administrator.

    [Fact]
    public async Task Begin_APlatformAdministrator_SignedInWithPasswordAndCode_WithinTheTime_IsStillAskedForTheCode()
    {
        GivenPlatformPermissions("users.read");
        GivenSession(AuthenticationMethods.Password.With(AuthenticationMethods.EmailCode), TimeSpan.FromMinutes(1));

        var started = await Begin().Handle(BeginCommand(), CancellationToken.None);

        started.Value.EmailCodeRequired.Should().BeTrue();
        _gateLog.Entries.Should().BeEmpty("no exemption was given");
    }

    [Fact]
    public async Task Begin_APasswordlessPlatformAdministrator_SignedInByCode_WithinTheTime_IsStillAskedForTheCode()
    {
        GivenPlatformPermissions("users.read");
        GivenSession(PasswordlessCode, TimeSpan.FromSeconds(30));

        (await Begin().Handle(BeginCommand(), CancellationToken.None)).Value.EmailCodeRequired.Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Complete_APlatformAdministrator_WithinTheTime_WithNoCode_IsAskedForIt_WithNothingSpent(bool hasPassword)
    {
        GivenPlatformPermissions("users.read");
        var methods = hasPassword ? AuthenticationMethods.Password.With(AuthenticationMethods.EmailCode) : PasswordlessCode;
        GivenSession(methods, TimeSpan.FromMinutes(1));

        var created = await Complete().Handle(CompleteCommand(emailCode: null), CancellationToken.None);

        created.FirstError.Code.Should().Be(TwoFactorErrors.EmailCodeRequired.Code);
        _challenges.Verify(c => c.TryConsumeRegistrationAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        AssertNothingStored();
    }

    [Fact]
    public async Task Begin_APersonWithNoPlatformPermission_KeepsTheExemption_ReadWithTheCallersToken()
    {
        using var source = new CancellationTokenSource();
        GivenSession(PasswordlessCode, TimeSpan.FromMinutes(1));

        var started = await Begin().Handle(BeginCommand(), source.Token);

        started.Value.EmailCodeRequired.Should().BeFalse();
        _claims.Verify(c => c.ResolveAsync(_userId, null, source.Token), Times.Once);
    }

    [Theory]
    [MemberData(nameof(SessionsTheExemptionDoesNotReach))]
    public async Task Begin_WhereTheExemptionWouldNotApply_NeverReadsThePlatformClaims(
        string because, AuthenticationMethods methods, int provedMinutesAgo)
    {
        GivenSession(methods, TimeSpan.FromMinutes(provedMinutesAgo));

        await Begin().Handle(BeginCommand(), CancellationToken.None);

        _claims.Verify(c => c.ResolveAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never, because);
    }

    public static TheoryData<string, AuthenticationMethods, int> SessionsTheExemptionDoesNotReach() => new()
    {
        { "a password proves no mailbox", AuthenticationMethods.Password, 1 },
        { "the code is past its time", PasswordlessCode, 6 },
        { "a second-factor bit beside the code (D-B3)", PasswordlessCode.With(AuthenticationMethods.Totp), 1 },
    };

    // ── A passkey for a second device (OI-358 B): who adds one, from which session, with what ──

    /// <summary>
    /// The gate as a table. Each row names the account, and answers for the six sessions of
    /// <see cref="Sessions"/> in their order, each proved a minute ago: <c>R</c> sign in again,
    /// <c>E</c> email sending is needed, <c>C</c> allowed with the emailed code, <c>N</c> allowed with
    /// no code. OI-358 B changed one row, marked below; before it, that row read as the next one.
    /// </summary>
    private static readonly (QualifyingSecondFactors Factors, bool Platform, bool EmailOn, string Answers)[] Table =
    [
        (QualifyingSecondFactors.None, false, true, "CRNCCC"),
        (QualifyingSecondFactors.None, true, true, "CRCCCC"),
        (QualifyingSecondFactors.None, false, false, "EREEEE"),
        (QualifyingSecondFactors.None, true, false, "EREEEE"),
        (PasskeyOnly, false, true, "CRNCNN"), // was RRRRNN
        (PasskeyOnly, true, true, "RRRRNN"),
        (PasskeyOnly, false, false, "RRRRNN"),
        (PasskeyOnly, true, false, "RRRRNN"),
        (AppOnly, false, true, "RRRRNN"),
        (AppOnly, true, true, "RRRRNN"),
        (AppOnly, false, false, "RRRRNN"),
        (AppOnly, true, false, "RRRRNN"),
        (AppAndPasskey, false, true, "RRRRNN"),
        (AppAndPasskey, true, true, "RRRRNN"),
        (AppAndPasskey, false, false, "RRRRNN"),
        (AppAndPasskey, true, false, "RRRRNN"),
    ];

    private static readonly (string Name, AuthenticationMethods Methods)[] Sessions =
    [
        ("password", AuthenticationMethods.Password),
        ("code of an account with a password", AuthenticationMethods.ForEmailCodeSignIn(accountHasPassword: true)),
        ("code of an account without one", AuthenticationMethods.ForEmailCodeSignIn(accountHasPassword: false)),
        ("provider", AuthenticationMethods.ExternalIdentity),
        ("password and app", AuthenticationMethods.Password.With(AuthenticationMethods.Totp)),
        ("passkey", AuthenticationMethods.Passkey.With(AuthenticationMethods.PasskeyUserVerified)),
    ];

    public static TheoryData<QualifyingSecondFactors, bool, bool, string, AuthenticationMethods, char> GateTable()
    {
        var rows = new TheoryData<QualifyingSecondFactors, bool, bool, string, AuthenticationMethods, char>();
        foreach (var (factors, platform, emailOn, answers) in Table)
        {
            for (var i = 0; i < Sessions.Length; i++)
            {
                rows.Add(factors, platform, emailOn, Sessions[i].Name, Sessions[i].Methods, answers[i]);
            }
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(GateTable))]
    public async Task TheGate_AnswersTheSame_AtTheOptions_TheSend_AndTheBind(
        QualifyingSecondFactors factors, bool platform, bool emailOn, string session, AuthenticationMethods methods, char answer)
    {
        GivenFactors(factors);
        GivenPlatformPermissions(platform ? ["users.read"] : []);
        _email.Enabled = emailOn;
        GivenSession(methods, TimeSpan.FromMinutes(1));
        _challenges.Setup(c => c.HasLiveRegistrationAsync(_userId, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var started = await Begin().Handle(BeginCommand(), CancellationToken.None);
        var sent = await Send().Handle(SendCommand(), CancellationToken.None);
        var boundWithoutCode = await Complete().Handle(CompleteCommand(emailCode: null), CancellationToken.None);

        if (answer is 'R' or 'E')
        {
            var refusal = answer == 'R' ? AuthErrors.ReauthenticationRequired.Code : PasskeyErrors.EmailRequired.Code;
            var boundWithCode = await Complete().Handle(CompleteCommand(), CancellationToken.None);
            new[] { started.FirstError.Code, sent.FirstError.Code, boundWithoutCode.FirstError.Code, boundWithCode.FirstError.Code }
                .Should().AllBe(refusal, session);
            _challenges.Verify(c => c.CreateAsync(It.IsAny<WebAuthnChallenge>(), It.IsAny<CancellationToken>()), Times.Never);
            AssertNothingSpent();
            return;
        }

        var codeAsked = answer == 'C';
        started.Value.EmailCodeRequired.Should().Be(codeAsked, session);
        sent.Value.EmailCodeRequired.Should().Be(codeAsked, session);
        _bindCodes.Verify(r => r.CreateAsync(It.IsAny<TwoFactorBindCode>(), It.IsAny<CancellationToken>()), codeAsked ? Times.Once() : Times.Never());
        if (codeAsked)
        {
            boundWithoutCode.FirstError.Code.Should().Be(TwoFactorErrors.EmailCodeRequired.Code, session);
            AssertNothingSpent();
            (await Complete().Handle(CompleteCommand(), CancellationToken.None)).IsError.Should().BeFalse(session);
        }
        else
        {
            boundWithoutCode.IsError.Should().BeFalse(session);
        }

        _passkeys.Verify(r => r.TryCreateAsync(
            It.IsAny<UserPasskey>(), UserPasskey.MaxLivePerAccount, codeAsked ? _liveCode.Id : null, SessionId, !emailOn, CancellationToken.None), Times.Once);
    }

    /// <summary>
    /// What eased the addition at the options is decided again at the bind: the app turned on, a
    /// platform permission given or email switched off in between, and the passkey is not added,
    /// whatever code came with it.
    /// </summary>
    [Theory]
    [InlineData("app")]
    [InlineData("permission")]
    [InlineData("email")]
    public async Task WhatEasedTheAddition_GoneBeforeTheBind_IsRefusedThere_WithNothingSpent(string change)
    {
        GivenFactors(PasskeyOnly);
        (await Begin().Handle(BeginCommand(), CancellationToken.None)).Value.EmailCodeRequired.Should().BeTrue();

        switch (change)
        {
            case "app": GivenFactors(AppAndPasskey); break;
            case "permission": GivenPlatformPermissions("users.read"); break;
            default: _email.Enabled = false; break;
        }

        var created = await Complete().Handle(CompleteCommand(), CancellationToken.None);

        created.FirstError.Code.Should().Be(AuthErrors.ReauthenticationRequired.Code);
        AssertNothingSpent();
    }

    [Fact]
    public async Task BesideItsPasskey_TheGateKeepsTheFactorsBefore_AndWritesItsOwnLine()
    {
        GivenFactors(PasskeyOnly);

        var session = await Gate().EnsureAsync(_userId, SessionId, CancellationToken.None);

        session.Value.FactorsBefore.Should().Be(PasskeyOnly, "the passkey it holds is not hidden from what follows");
        var line = _gateLog.Entries.Should().ContainSingle().Which;
        line.Level.Should().Be(LogLevel.Information);
        line.Message.Should().Contain("beside another");
        line.Values.Should().Equal(_userId.ToString());
    }

    [Fact]
    public async Task BesideItsPasskey_ThePlatformClaimsAreReadOnce_AndOnlyWhereTheyDecide()
    {
        // The session whose code is also counted: the second question is answered by the first read.
        GivenFactors(PasskeyOnly);
        GivenSession(PasswordlessCode, TimeSpan.FromMinutes(1));
        await Begin().Handle(BeginCommand(), CancellationToken.None);
        _claims.Verify(c => c.ResolveAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Once);

        GivenSession(AuthenticationMethods.Password.With(AuthenticationMethods.Totp), TimeSpan.FromMinutes(1));
        await Begin().Handle(BeginCommand(), CancellationToken.None);
        GivenSession(AuthenticationMethods.Password, TimeSpan.FromMinutes(1));
        GivenFactors(AppAndPasskey);
        await Begin().Handle(BeginCommand(), CancellationToken.None);
        GivenFactors(PasskeyOnly);
        _email.Enabled = false;
        await Begin().Handle(BeginCommand(), CancellationToken.None);

        _claims.Verify(c => c.ResolveAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Once,
            "a two-factor session, an account with the app and email off are answered without them");
    }

    [Fact]
    public async Task BesideItsPasskey_TheLivePasskeyIsExcluded_AndTheSameEventIsPublished()
    {
        GivenFactors(PasskeyOnly);
        var held = PasskeyTestDoubles.Live(_userId, DateTime.UtcNow.AddDays(-3), "Phone");
        _passkeys.Setup(r => r.GetLiveAsync(_userId, PasskeyTestDoubles.RpId, It.IsAny<CancellationToken>())).ReturnsAsync([held]);

        await Begin().Handle(BeginCommand(), CancellationToken.None);
        var created = await Complete().Handle(CompleteCommand(), CancellationToken.None);

        created.IsError.Should().BeFalse();
        _verifier.Verify(v => v.CreateRegistrationOptions(
            It.IsAny<PasskeyRelyingParty>(), It.IsAny<PasskeyRegistrationSubject>(),
            It.Is<IReadOnlyList<byte[]>>(excluded => excluded.Count == 1 && excluded[0].SequenceEqual(held.CredentialId))), Times.Once);
        _publisher.Verify(p => p.Publish(
            It.Is<PasskeyRegisteredEvent>(e => e.UserId == _userId && e.RegisteredBy == _userId && e.Name == "Laptop"
                && e.Email == "owner@example.com" && e.DeviceName == DeviceName),
            CancellationToken.None), Times.Once, "the audit row and the notice come from this event");
    }

    [Fact]
    public async Task BesideItsPasskey_TheLimitOfTenStands()
    {
        GivenFactors(PasskeyOnly);
        var ten = Enumerable.Range(0, UserPasskey.MaxLivePerAccount)
            .Select(_ => PasskeyTestDoubles.Live(_userId, DateTime.UtcNow.AddDays(-10)))
            .ToList();
        _passkeys.Setup(r => r.GetLiveAsync(_userId, PasskeyTestDoubles.RpId, It.IsAny<CancellationToken>())).ReturnsAsync(ten);

        (await Begin().Handle(BeginCommand(), CancellationToken.None)).FirstError.Code.Should().Be(PasskeyErrors.LimitReached.Code);
    }

    // ── Fixture ──

    private void AssertNothingSpent()
    {
        _bindCodes.Verify(r => r.TryReserveAttemptAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        _challenges.Verify(c => c.TryConsumeRegistrationAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        AssertNothingStored();
    }

    /// <summary>
    /// The real window in front of the gate: a session of <paramref name="methods"/> that signed in
    /// <paramref name="signedInAgo"/>, with a token issued now and, when given, a proof since.
    /// </summary>
    private ReauthenticationGuard RealGuard(
        int windowMinutes,
        TimeSpan signedInAgo,
        AuthenticationMethods methods,
        (AuthenticationMethods Methods, TimeSpan Ago)? lastProof = null)
    {
        var sessions = new Mock<IUserSessionRepository>();
        sessions.Setup(r => r.GetByIdAsync(SessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateUserSession(
                id: SessionId, userId: _userId, createdAt: _clock.UtcNow - signedInAgo, methods: methods));
        if (lastProof is { } proof)
        {
            sessions.Setup(r => r.GetLastProofAsync(SessionId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new SessionProof(_clock.UtcNow - proof.Ago, proof.Methods));
        }

        var token = new Mock<ICurrentAccessToken>();
        token.SetupGet(t => t.IssuedAtUtc).Returns(_clock.UtcNow);

        return new ReauthenticationGuard(
            sessions.Object,
            TestHelpers.CreateOptions(new TwoFactorSettings { ReauthenticationMaxAgeMinutes = windowMinutes }),
            token.Object,
            _clock,
            NullLogger<ReauthenticationGuard>.Instance);
    }

    private void GivenSession(AuthenticationMethods methods) =>
        _guard.Setup(g => g.EnsureRecentSignInAsync(_userId, SessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RecentSession(SessionId, DeviceName, methods));

    /// <summary>
    /// A recent session whose methods were proved <paramref name="ago"/>, by the gate's clock as it
    /// reads now: the time stays put when a test moves the clock on.
    /// </summary>
    private void GivenSession(AuthenticationMethods methods, TimeSpan ago)
    {
        var provedAtUtc = _clock.UtcNow - ago;
        _guard.Setup(g => g.EnsureRecentSignInAsync(_userId, SessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RecentSession(SessionId, DeviceName, methods, provedAtUtc));
    }

    private void GivenFactors(QualifyingSecondFactors factors) =>
        _store.Setup(s => s.GetQualifyingFactorsAsync(_userId, It.IsAny<CancellationToken>())).ReturnsAsync(factors);

    private void GivenPlatformPermissions(params string[] permissions) =>
        _claims.Setup(c => c.ResolveAsync(_userId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TokenClaims([], permissions, []));

    private void GivenInsertOutcome(PasskeyInsertOutcome outcome) =>
        _passkeys.Setup(r => r.TryCreateAsync(It.IsAny<UserPasskey>(), UserPasskey.MaxLivePerAccount, It.IsAny<Guid?>(), It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(outcome);

    private TwoFactorBindCode GivenLiveCode()
    {
        var code = new TwoFactorBindCode(
            Guid.NewGuid(), _userId, StoredHash, DateTime.UtcNow.AddMinutes(10), null, 0, "203.0.113.7", DateTime.UtcNow);
        _bindCodes.Setup(r => r.GetLiveForUserAsync(_userId, It.IsAny<CancellationToken>())).ReturnsAsync(code);
        _bindCodes.Setup(r => r.TryReserveAttemptAsync(code.Id, TwoFactorBindCode.MaxAttempts, It.IsAny<CancellationToken>())).ReturnsAsync(1);
        _otpHasher.Setup(h => h.Verify(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns<string, string, string>((scope, submitted, stored) =>
                scope == FirstFactorEmailProof.HashScope(_userId) && submitted == EmailCode && stored == StoredHash);
        return code;
    }

    private void AssertNothingStored()
    {
        _passkeys.Verify(r => r.TryCreateAsync(It.IsAny<UserPasskey>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
        _publisher.Verify(p => p.Publish(It.IsAny<PasskeyRegisteredEvent>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private PasskeyRegistrationGate Gate(IReauthenticationGuard? guard = null) =>
        new(guard ?? _guard.Object, _store.Object, new FirstFactorEmailProofPolicy(TestHelpers.CreateOptions(_email)),
            new EmailCodeFullProofRule(_claims.Object), TestHelpers.CreateOptions(_passkeySettings), _clock, _gateLog);

    private FirstFactorEmailProof EmailProof() =>
        new(_bindCodes.Object, _users.Object, _notifications.Object, _otpGenerator.Object, _otpHasher.Object,
            TestHelpers.CreateOptions(_email), TimeProvider.System, NullLogger<FirstFactorEmailProof>.Instance);

    private BeginPasskeyRegistrationCommandHandler Begin(PasskeyFeature? feature = null, IReauthenticationGuard? guard = null) =>
        new(feature ?? PasskeyTestDoubles.Feature(), Gate(guard), _users.Object, _passkeys.Object, _challenges.Object,
            _verifier.Object, _tokens.Object, _hasher, TimeProvider.System);

    private CompletePasskeyRegistrationCommandHandler Complete() =>
        new(PasskeyTestDoubles.Feature(), Gate(), _users.Object, _passkeys.Object, _challenges.Object, _verifier.Object,
            _hasher, EmailProof(), _publisher.Object, TimeProvider.System, NullLogger<CompletePasskeyRegistrationCommandHandler>.Instance);

    private SendPasskeyRegistrationEmailCodeCommandHandler Send() =>
        new(PasskeyTestDoubles.Feature(), Gate(), _challenges.Object, EmailProof());

    private BeginPasskeyRegistrationCommand BeginCommand() => new(_userId, SessionId);

    private CompletePasskeyRegistrationCommand CompleteCommand(
        string? handle = Handle, bool repeated = false, string? name = "Laptop", string? emailCode = EmailCode) =>
        new(_userId, SessionId, handle, repeated, ResponseJson, name, emailCode);

    private SendPasskeyRegistrationEmailCodeCommand SendCommand() => new(_userId, SessionId, "203.0.113.7");
}
