using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Tests.Helpers;
using MediatR;
using Microsoft.Extensions.Logging;
using Auth.Domain.ValueObjects;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// Covers the decision the new-device alert turns on, exercised through
/// <see cref="LoginResponseBuilder"/> because that is the single point every
/// successful sign-in passes through.
/// </summary>
/// <remarks>
/// <para>
/// S25 PR A (AD3, AD15): the device is recorded after the sign-in's own rows, in its
/// own guard, whether or not alerts are on; the account's very first sign-in is told
/// from the database's previous sign-in (<see cref="PriorSignIn"/>), never from an
/// empty ledger; the notice leaves after the success rows, not cancellable by the
/// client.
/// </para>
/// <para>
/// Deliberate breaks, each seen red: decide the first device from an empty ledger
/// again (the old <c>HasAnyAsync</c> rule); look the floor up per device; return early
/// when alerts are off; publish before <c>RecordSignInAsync</c>; call the tracking from
/// inside the session-row guard again.
/// </para>
/// </remarks>
public class NewDeviceAlertTests
{
    private const string ChromeOnWindows =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120.0 Safari/537.36";

    private const string Address = "203.0.113.10";

    private readonly Mock<IUserKnownDeviceRepository> _devicesMock = new();
    private readonly Mock<IPublisher> _publisherMock = new();
    private readonly Mock<IUserSessionRepository> _sessionsMock = new();
    private readonly Mock<IAccountLockout> _lockoutMock = new();
    private readonly Mock<ILoginAttemptRepository> _attemptsMock = new();
    private readonly CapturingLogger<LoginResponseBuilder> _log = new();
    private readonly CapturingLogger<Auth_API.Modules.Authentication.EventHandlers.SignInRiskEventHandler> _riskLog = new();
    private readonly User _user = TestHelpers.CreateUser(email: "user@example.com");

    public NewDeviceAlertTests()
    {
        // An account that has signed in before, unless a test says otherwise.
        GivenPriorSignIn(PriorSignIn.At(DateTime.UtcNow.AddDays(-3)));

        // Since S25 PR C a platform sign-in's notice is decided by the risk handler (AD7):
        // the hand-over runs through the real one (Monitor), which publishes the notice
        // through this same publisher, so every count below still sees it.
        SignInRisk.SignInRiskHandOver.Route(_publisherMock, log: _riskLog);
    }

    /// <summary>Builds the subject with every collaborator stubbed to succeed.</summary>
    private LoginResponseBuilder CreateBuilder(NotificationSettings? notifications = null)
    {
        var claims = new Mock<ITokenClaimsResolver>();
        claims.Setup(r => r.ResolveAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TokenClaims([], [], []));

        var jwt = new Mock<IJwtTokenService>();
        jwt.Setup(s => s.GenerateAccessToken(
                It.IsAny<User>(), It.IsAny<IEnumerable<string>>(), It.IsAny<IEnumerable<string>>(),
                It.IsAny<AccessTokenAuthentication>(),
                It.IsAny<Guid>(), It.IsAny<IEnumerable<(Guid OrganizationId, string Code)>?>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<TokenOrganization?>()))
            .Returns("access-token");
        jwt.Setup(s => s.GenerateRefreshToken()).Returns("refresh-token");
        jwt.Setup(s => s.GetTokenId(It.IsAny<string>())).Returns(Guid.NewGuid().ToString());

        var keys = new FakeCredentialHasher();
        keys.MapAll(_ => "hash");

        return new LoginResponseBuilder(
            claims.Object,
            TestHelpers.CreatePlatformMfaPolicy(),
            jwt.Object,
            keys,
            _lockoutMock.Object,
            _attemptsMock.Object,
            _sessionsMock.Object,
            new Mock<IIdpSessionRepository>().Object,
            _devicesMock.Object,
            new Mock<IGeoIpLookup>().Object,
            new Mock<ICredentialRevocationService>().Object,
            _publisherMock.Object,
            TestHelpers.CreateOptions(new JwtSettings
            {
                Issuer = "test",
                AccessTokenLifetimeMinutes = 15,
                RefreshTokenLifetimeDays = 7
            }),
            TestHelpers.CreateOptions(new IdentityProviderSettings()),
            TestHelpers.CreateOptions(notifications ?? new NotificationSettings()),
            // Default settings mean MaxConcurrentSessions = 0, so the session
            // limit stays out of the way of what these tests are about.
            TestHelpers.CreateOptions(new SessionSettings()),
            TimeProvider.System,
            TestHelpers.BrowserSignIn(),
            TestHelpers.ClientAddress(),
            _log);
    }

    private Task<ErrorOr.ErrorOr<Auth.Application.DTOs.LoginResponse>> Sign(
        string? userAgent = ChromeOnWindows,
        NotificationSettings? notifications = null,
        string? deviceId = null,
        Guid? applicationId = null,
        CancellationToken cancellationToken = default) =>
        CreateBuilder(notifications).BuildAsync(
            _user, Address, userAgent, deviceId, AuthenticationMethods.Password, passwordProven: false, cancellationToken,
            establishIdpSession: false, applicationId: applicationId);

    private void GivenPriorSignIn(PriorSignIn prior) =>
        _lockoutMock
            .Setup(l => l.RecordSignInAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(prior);

    private void GivenDeviceIsUnknown(bool insertWins = true)
    {
        _devicesMock
            .Setup(r => r.GetAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserKnownDevice?)null);
        _devicesMock
            .Setup(r => r.UpsertAsync(It.IsAny<UserKnownDevice>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(insertWins);
    }

    /// <summary>Captures the row the ledger was asked to insert.</summary>
    private List<UserKnownDevice> CaptureLedgerWrites(bool insertWins = true)
    {
        var rows = new List<UserKnownDevice>();
        _devicesMock
            .Setup(r => r.UpsertAsync(It.IsAny<UserKnownDevice>(), It.IsAny<CancellationToken>()))
            .Callback<UserKnownDevice, CancellationToken>((d, _) => rows.Add(d))
            .ReturnsAsync(insertWins);
        return rows;
    }

    private void VerifyAlerted(Times times) =>
        _publisherMock.Verify(
            p => p.Publish(It.IsAny<NewDeviceSignInEvent>(), It.IsAny<CancellationToken>()),
            times);

    // ===== who is told =====

    [Fact]
    public async Task TheAccountsFirstSignIn_IsRecordedButNotAlerted()
    {
        // Alerting here would report the sign-in the user is performing right
        // now, moments after registering.
        GivenPriorSignIn(PriorSignIn.Never);
        GivenDeviceIsUnknown();
        var rows = CaptureLedgerWrites();

        await Sign();

        VerifyAlerted(Times.Never());
        rows.Should().ContainSingle().Which.LastAlertSentAt.Should().BeNull("no notice, so no stamp");
        _devicesMock.Verify(
            r => r.GetLastAlertAtAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never,
            "a sign-in that cannot be alerted costs no floor lookup");
    }

    [Fact]
    public async Task AnAccountThatSignedInBefore_WithAnEmptyLedger_IsAlerted()
    {
        // The defect AD15 closes: the ledger was empty because alerts were off for a
        // while, or because the account predates the ledger, and the next new device
        // was taken for the account's first and passed in silence.
        GivenPriorSignIn(PriorSignIn.At(DateTime.UtcNow.AddDays(-40)));
        GivenDeviceIsUnknown();
        // The ledger is empty. The rule must not need to ask; the old one did.
        _devicesMock
            .Setup(r => r.GetForUserAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        await Sign();

        VerifyAlerted(Times.Once());
    }

    [Fact]
    public async Task AnUnknownPreviousSignIn_CountsAsSignedInBefore()
    {
        // The statement matched no row: a notice is never withheld for want of a reading.
        GivenPriorSignIn(PriorSignIn.Unknown);
        GivenDeviceIsUnknown();

        await Sign();

        VerifyAlerted(Times.Once());
    }

    [Fact]
    public async Task TheDecisionReadsTheDatabasesPreviousSignIn_NotTheEntityInMemory()
    {
        // Every exit calls User.RecordSuccessfulLogin first, which sets LastLoginAt to
        // now. Reading it would make every account look as if it had signed in before.
        _user.RecordSuccessfulLogin(AuthenticationMethods.Password, Address, ChromeOnWindows);
        _user.LastLoginAt.Should().NotBeNull();
        GivenPriorSignIn(PriorSignIn.Never);
        GivenDeviceIsUnknown();

        await Sign();

        VerifyAlerted(Times.Never());
    }

    // ===== what the sign-in pages are told (OI-357) =====

    /// <summary>
    /// The answer says "first sign-in" from the same reading as the notice above, to the person's
    /// own sign-in alone. Deliberate breaks, each verified red: <c>user.LastLoginAt</c> read in its
    /// place; <see cref="PriorSignIn.Unknown"/> taken for "first"; given in the code exchange too.
    /// </summary>
    [Theory]
    [InlineData("never", false, true)]
    [InlineData("before", false, null)]
    [InlineData("unknown", false, null)]
    [InlineData("never", true, null)]
    [InlineData("before", true, null)]
    [InlineData("unknown", true, null)]
    public async Task OnlyTheAccountsFirstSignInHere_IsAnsweredAsTheFirst(string history, bool forAnApplication, bool? expected)
    {
        _user.RecordSuccessfulLogin(AuthenticationMethods.Password, Address, ChromeOnWindows);
        GivenPriorSignIn(history switch
        {
            "never" => PriorSignIn.Never,
            "before" => PriorSignIn.At(DateTime.UtcNow.AddDays(-3)),
            _ => PriorSignIn.Unknown
        });

        var response = (await Sign(applicationId: forAnApplication ? Guid.NewGuid() : null)).Value;

        response.FirstSignIn.Should().Be(expected);
        var options = new System.Text.Json.JsonSerializerOptions();
        Auth_API.Common.ApiJsonOptions.Apply(options);
        var body = System.Text.Json.JsonSerializer.SerializeToElement(response, options);
        body.TryGetProperty("firstSignIn", out var written).Should().Be(expected is true, "an absent member is the body every client always read");
        if (expected is true) written.GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task NewDeviceOnAnEstablishedAccount_Alerts()
    {
        GivenDeviceIsUnknown();

        await Sign();

        _publisherMock.Verify(
            p => p.Publish(
                It.Is<NewDeviceSignInEvent>(e =>
                    e.UserId == _user.Id &&
                    e.DeviceName == "Chrome on Windows" &&
                    e.IpAddress == Address),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task TheStamp_IsWrittenExactlyWhenTheNoticeIsDue()
    {
        GivenDeviceIsUnknown();
        var rows = CaptureLedgerWrites();

        await Sign();

        VerifyAlerted(Times.Once());
        rows.Should().ContainSingle().Which.LastAlertSentAt.Should().NotBeNull();
    }

    [Fact]
    public async Task RecognisedDevice_DoesNotAlertAndRefreshesTheSighting()
    {
        var known = UserKnownDevice.Create(_user.Id, "hash", "Chrome on Windows");
        _devicesMock
            .Setup(r => r.GetAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(known);

        // A recognised device names itself (OI-305, rule 2: a platform sign-in without an
        // identifier is a new device whatever row it matches).
        await Sign(deviceId: "device-abc");

        VerifyAlerted(Times.Never());
        _devicesMock.Verify(
            r => r.UpsertAsync(known, It.IsAny<CancellationToken>()), Times.Once);
        // A recognised device must not cost the extra probes.
        _devicesMock.Verify(
            r => r.GetLastAlertAtAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ===== the per-user floor =====

    [Fact]
    public async Task WithinTheAlertFloor_RecordsTheDeviceButStaysQuiet()
    {
        // Someone clearing site data every session presents a new signature each
        // time; the floor is what stops that becoming an email per login. The floor
        // is the user's last alert, whichever device it named: this device has no
        // stamp of its own, so a per-device lookup would let it through.
        GivenDeviceIsUnknown();
        _devicesMock
            .Setup(r => r.GetLastAlertAtAsync(_user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DateTime.UtcNow.AddMinutes(-5));
        var rows = CaptureLedgerWrites();

        await Sign(notifications: new NotificationSettings { NewDeviceAlertMinIntervalMinutes = 60 });

        VerifyAlerted(Times.Never());
        rows.Should().ContainSingle().Which.LastAlertSentAt.Should().BeNull();
        _devicesMock.Verify(
            r => r.GetLastAlertAtAsync(_user.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PastTheAlertFloor_Alerts()
    {
        GivenDeviceIsUnknown();
        _devicesMock
            .Setup(r => r.GetLastAlertAtAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DateTime.UtcNow.AddMinutes(-90));

        await Sign(notifications: new NotificationSettings { NewDeviceAlertMinIntervalMinutes = 60 });

        VerifyAlerted(Times.Once());
    }

    // ===== the insert decides =====

    [Fact]
    public async Task LosingTheInsertRace_DoesNotAlertTwice()
    {
        // Two concurrent sign-ins from the same new device both see it as
        // unknown; only the one that created the row is the discovery.
        GivenDeviceIsUnknown(insertWins: false);

        await Sign();

        VerifyAlerted(Times.Never());
    }

    [Fact]
    public async Task OfTwoSignInsFromOneNewDevice_OnlyTheOneWhoseInsertWonSendsTheNotice()
    {
        // The builder's half of the race: the notice follows the insert's answer.
        // The race itself is the database's (UserKnownDeviceUpsertSqlTests); these
        // mocks answer at once, so the two sign-ins here run one after the other.
        GivenDeviceIsUnknown();
        _devicesMock
            .SetupSequence(r => r.UpsertAsync(It.IsAny<UserKnownDevice>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true)
            .ReturnsAsync(false);

        await Task.WhenAll(Sign(), Sign());

        VerifyAlerted(Times.Once());
    }

    // ===== alerts off =====

    [Fact]
    public async Task Disabled_StillRecordsTheDevice_AndAlertsNobody()
    {
        // The ledger used to stop filling while alerts were off, so the first device
        // after switching them back on looked like the account's first ever.
        GivenDeviceIsUnknown();
        var rows = CaptureLedgerWrites();

        await Sign(notifications: new NotificationSettings { NewDeviceAlertEnabled = false });

        VerifyAlerted(Times.Never());
        rows.Should().ContainSingle().Which.LastAlertSentAt.Should().BeNull();
        _devicesMock.Verify(
            r => r.GetLastAlertAtAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ===== order and isolation =====

    [Fact]
    public async Task TheDevice_IsRecordedAfterTheSuccessRows_AndTheNoticeLeavesLast_NotCancellable()
    {
        var order = new List<string>();
        _lockoutMock
            .Setup(l => l.RecordSignInAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("last-login"))
            .ReturnsAsync(PriorSignIn.At(DateTime.UtcNow.AddDays(-1)));
        _attemptsMock
            .Setup(r => r.CreateAsync(It.IsAny<LoginAttempt>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("attempt-row"))
            .Returns(Task.CompletedTask);
        _devicesMock
            .Setup(r => r.GetAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("ledger"))
            .ReturnsAsync((UserKnownDevice?)null);
        _devicesMock
            .Setup(r => r.UpsertAsync(It.IsAny<UserKnownDevice>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        CancellationToken published = new(canceled: true);
        _publisherMock
            .Setup(p => p.Publish(It.IsAny<NewDeviceSignInEvent>(), It.IsAny<CancellationToken>()))
            .Callback<NewDeviceSignInEvent, CancellationToken>((_, token) => { order.Add("notice"); published = token; })
            .Returns(Task.CompletedTask);
        using var request = new CancellationTokenSource();

        await Sign(cancellationToken: request.Token);

        order.Should().Equal("last-login", "attempt-row", "ledger", "notice");
        published.Should().Be(CancellationToken.None, "the sign-in is committed; its notice must not depend on the client waiting");
    }

    [Fact]
    public async Task DeviceRepositoryFailure_StillCompletesTheSignIn()
    {
        // The ledger has its own guard after the success rows, so a notification
        // problem can never cost the user their login.
        _devicesMock
            .Setup(r => r.GetAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database unavailable"));

        var response = await Sign();

        response.IsError.Should().BeFalse();
        response.Value.Token!.AccessToken.Should().Be("access-token");
        VerifyAlerted(Times.Never());
        _log.Entries.Should().Contain(e =>
            e.Level == LogLevel.Warning && e.Message.Contains("Failed to record the device", StringComparison.Ordinal));
        _attemptsMock.Verify(
            r => r.CreateAsync(It.Is<LoginAttempt>(a => a.IsSuccess), It.IsAny<CancellationToken>()), Times.Once,
            "the success row is written before the ledger is touched");
    }

    /// <summary>
    /// The client leaving while its device is recorded stops nothing (OI-341): the sign-in is already
    /// saved, so its device is recorded and its owner told as for anybody who waits.
    /// </summary>
    [Fact]
    public async Task TheClientLeavingDuringTheDeviceStep_StillRecordsTheDevice()
    {
        GivenDeviceIsUnknown();
        using var request = new CancellationTokenSource();
        _devicesMock
            .Setup(r => r.GetAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() => request.Cancel())
            .ReturnsAsync((UserKnownDevice?)null);

        var response = await Sign(cancellationToken: request.Token);

        response.IsError.Should().BeFalse();
        _devicesMock.Verify(r => r.UpsertAsync(It.IsAny<UserKnownDevice>(), CancellationToken.None), Times.Once);
        VerifyAlerted(Times.Once());
    }

    [Fact]
    public async Task ASessionRowFailure_FailsTheSignIn_AndAnnouncesNoDevice()
    {
        // The row decides whether the session's refreshes are answered (OI-114): with no row there is no
        // sign-in, so there is no browser to record and none to announce.
        GivenDeviceIsUnknown();
        _sessionsMock
            .Setup(r => r.CreateWithFirstTokenAsync(
                It.IsAny<UserSession>(), It.IsAny<RefreshToken>(), It.IsAny<SignInPremise>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("session insert failed"));

        await FluentActions.Awaiting(() => Sign()).Should().ThrowAsync<InvalidOperationException>();

        _devicesMock.Verify(r => r.UpsertAsync(It.IsAny<UserKnownDevice>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyAlerted(Times.Never());
    }

    [Fact]
    public async Task AFailingPublication_DoesNotFailTheSignIn()
    {
        GivenDeviceIsUnknown();
        _publisherMock
            .Setup(p => p.Publish(It.IsAny<NewDeviceSignInEvent>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("dispatch failed"));

        var response = await Sign();

        response.IsError.Should().BeFalse();
        // A platform sign-in's notice is published by the risk handler since S25 PR C (AD7),
        // so its failure is that handler's line.
        _riskLog.Entries.Should().Contain(e =>
            e.Level == LogLevel.Warning && e.Message.Contains("new-device notice", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheCodeExchange_RecordsTheDeviceAndDecidesTheAlert()
    {
        // D-S25-2 (a), the owner's decision of 2026-12-06: the card would take the
        // exchange out of the ledger, but since OI-178 it records the person's browser,
        // and a sign-in cookie replayed from a browser of another family or system is
        // told by this notice (ServerSideSignInOriginTests TA3); one replayed with the
        // owner's own browser and system in its user agent is not. So the exchange
        // keeps recording the device and deciding the notice, under PR A's rules.
        GivenDeviceIsUnknown();

        await Sign(applicationId: Guid.NewGuid());

        _devicesMock.Verify(
            r => r.UpsertAsync(It.IsAny<UserKnownDevice>(), It.IsAny<CancellationToken>()), Times.Once);
        VerifyAlerted(Times.Once());
    }

    // ===== the answer the ledger gives (read by PR B's evaluator) =====

    private Task<DeviceSighting> Track(string? deviceId, PriorSignIn? prior = null, bool platformSignIn = true)
    {
        var hash = UserKnownDevice.ComputeHash(deviceId, "Chrome", "Windows");
        var legacy = deviceId is null ? null : UserKnownDevice.ComputeHash(null, "Chrome", "Windows");
        return CreateBuilder().TrackDeviceAsync(
            _user, hash, legacy, "Chrome on Windows", platformSignIn, prior ?? PriorSignIn.At(DateTime.UtcNow.AddDays(-1)),
            DateTime.UtcNow, CancellationToken.None);
    }

    [Fact]
    public async Task AMatchingDeviceIdentifier_IsKnown()
    {
        _devicesMock
            .Setup(r => r.GetAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UserKnownDevice.Create(_user.Id, "hash", "Chrome on Windows"));

        (await Track("device-abc")).Should().Be(new DeviceSighting(DeviceNovelty.Known, AlertEligible: false));
    }

    /// <summary>
    /// T1 of OI-305, replacing <c>AMatchWithoutAnIdentifier_IsNew_ButStaysQuiet</c> by the owner's
    /// rule 2 (D-199-1, 2026-12-06): a platform sign-in without an identifier is a new device. Its
    /// signature is the browser family and system alone, which anyone can match by sending that
    /// user agent; it used to spare the email, and so spared it for whoever held the password.
    /// </summary>
    [Fact]
    public async Task AMatchWithoutAnIdentifier_OnThePlatform_IsNew_AndDue()
    {
        GivenAnIdentifierlessRow();
        GivenTheStampLands();

        (await Track(deviceId: null)).Should().Be(new DeviceSighting(DeviceNovelty.New, AlertEligible: true));
    }

    // ===== rule 2: a platform sign-in without an identifier is a new device (OI-305) =====

    private static readonly string IdentifierlessChrome = UserKnownDevice.ComputeHash(null, "Chrome", "Windows");

    private UserKnownDevice GivenAnIdentifierlessRow()
    {
        var row = UserKnownDevice.Create(_user.Id, IdentifierlessChrome, "Chrome on Windows");
        _devicesMock
            .Setup(r => r.GetAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(row);
        return row;
    }

    /// <summary>The row is outside the floor, so the conditional stamp writes and says so.</summary>
    private void GivenTheStampLands() =>
        _devicesMock
            .Setup(r => r.StampAlertAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

    private void VerifyStamped(Times times) =>
        _devicesMock.Verify(
            r => r.StampAlertAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            times);

    [Fact]
    public async Task APlatformSignInWithoutAnIdentifier_MatchingARow_SendsTheNotice_AndStampsThatRow()
    {
        var row = GivenAnIdentifierlessRow();
        DateTime? alertedAt = null;
        DateTime? floorStartsAt = null;
        _devicesMock
            .Setup(r => r.StampAlertAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, string, DateTime, DateTime, CancellationToken>((_, _, at, floor, _) =>
            {
                alertedAt = at;
                floorStartsAt = floor;
            })
            .ReturnsAsync(true);

        await Sign(notifications: new NotificationSettings { NewDeviceAlertMinIntervalMinutes = 60 });

        _publisherMock.Verify(
            p => p.Publish(
                It.Is<NewDeviceSignInEvent>(e => e.UserId == _user.Id && e.DeviceName == "Chrome on Windows" && e.IpAddress == Address),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _devicesMock.Verify(
            r => r.StampAlertAsync(_user.Id, IdentifierlessChrome, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Once);
        (alertedAt - floorStartsAt).Should().Be(TimeSpan.FromMinutes(60), "the stamp refuses a row stamped inside the floor");
        _devicesMock.Verify(r => r.UpsertAsync(row, It.IsAny<CancellationToken>()), Times.Once, "the row is touched as well");
    }

    [Fact]
    public async Task APlatformSignInWithoutAnIdentifier_InsideTheFloor_IsQuiet_AndStampsNothing()
    {
        GivenAnIdentifierlessRow();
        GivenTheStampLands();
        _devicesMock
            .Setup(r => r.GetLastAlertAtAsync(_user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DateTime.UtcNow.AddMinutes(-5));

        await Sign(notifications: new NotificationSettings { NewDeviceAlertMinIntervalMinutes = 60 });

        VerifyAlerted(Times.Never());
        VerifyStamped(Times.Never());
    }

    [Fact]
    public async Task APlatformSignInWithoutAnIdentifier_OnTheAccountsFirstSignIn_IsQuiet()
    {
        GivenPriorSignIn(PriorSignIn.Never);
        GivenAnIdentifierlessRow();
        GivenTheStampLands();

        await Sign();

        VerifyAlerted(Times.Never());
        VerifyStamped(Times.Never());
    }

    [Fact]
    public async Task APlatformSignInWithoutAnIdentifier_WithAlertsOff_IsQuiet_ButTheRowIsStillTouched()
    {
        var row = GivenAnIdentifierlessRow();
        GivenTheStampLands();

        await Sign(notifications: new NotificationSettings { NewDeviceAlertEnabled = false });

        VerifyAlerted(Times.Never());
        VerifyStamped(Times.Never());
        _devicesMock.Verify(r => r.UpsertAsync(row, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// T3: two such sign-ins of one signature, both past their read of the floor before either
    /// stamps. The read alone would send two notices; the conditional stamp, modelled here as the
    /// database applies it, lets one through. The SQL condition is pinned by
    /// <c>UserKnownDeviceRuleSqlTests</c>.
    /// </summary>
    [Fact]
    public async Task TwoPlatformSignInsWithoutAnIdentifier_ThatBothReadTheFloorAsClear_SendOneNotice()
    {
        GivenAnIdentifierlessRow();
        var reads = 0;
        var bothRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _devicesMock
            .Setup(r => r.GetLastAlertAtAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                if (Interlocked.Increment(ref reads) == 2)
                {
                    bothRead.SetResult();
                }

                // Bounded: a regression where only one sign-in reads the floor goes red
                // (the reads count below) instead of hanging the run.
                await bothRead.Task.WaitAsync(TimeSpan.FromSeconds(10));
                return (DateTime?)null;
            });
        var gate = new object();
        DateTime? stamp = null;
        _devicesMock
            .Setup(r => r.StampAlertAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, string _, DateTime at, DateTime floorStartsAt, CancellationToken _) =>
            {
                lock (gate)
                {
                    if (stamp is { } previous && previous > floorStartsAt)
                    {
                        return false;
                    }

                    stamp = at;
                    return true;
                }
            });

        await Task.WhenAll(Sign(), Sign());

        reads.Should().Be(2, "both sign-ins read the floor before either stamped");
        VerifyStamped(Times.Exactly(2));
        VerifyAlerted(Times.Once());
    }

    /// <summary>
    /// T4: an application's sign-in (the code exchange) without an identifier keeps today's
    /// silence. Rule 2 is the owner's rule for the platform's own sign-in; the stamp would land
    /// here, so only that condition keeps it quiet.
    /// </summary>
    [Fact]
    public async Task AnApplicationSignInWithoutAnIdentifier_MatchingARow_StaysQuiet_AsBefore()
    {
        GivenAnIdentifierlessRow();
        GivenTheStampLands();

        await Sign(applicationId: Guid.NewGuid());

        VerifyAlerted(Times.Never());
        VerifyStamped(Times.Never());
        (await Track(deviceId: null, platformSignIn: false))
            .Should().Be(new DeviceSighting(DeviceNovelty.New, AlertEligible: false));
    }

    [Fact]
    public async Task AnAdoptedLegacySignature_IsNew_AndStaysQuiet()
    {
        GivenDeviceIsUnknown();
        GivenLegacyRowIsAdopted();

        (await Track("device-abc")).Should().Be(new DeviceSighting(DeviceNovelty.New, AlertEligible: false));
    }

    [Fact]
    public async Task AnUnseenDevice_IsNew_AndDue()
    {
        GivenDeviceIsUnknown();

        (await Track("device-abc")).Should().Be(new DeviceSighting(DeviceNovelty.New, AlertEligible: true));
    }

    [Fact]
    public async Task ALedgerFault_IsUnknown_AndNotDue()
    {
        _devicesMock
            .Setup(r => r.GetAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("ledger timed out"));

        (await Track("device-abc")).Should().Be(DeviceSighting.Unknown);
    }

    // ===== labels and signatures =====

    [Fact]
    public async Task UnparseableUserAgent_StillTracksButNamesNothing()
    {
        GivenDeviceIsUnknown();

        await Sign("curl/8.4.0");

        _publisherMock.Verify(
            p => p.Publish(
                It.Is<NewDeviceSignInEvent>(e => e.DeviceName == null),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task SessionCarriesTheSameSignatureTheLedgerWasKeyedOn()
    {
        // The whole point of the linkage: if these two ever derive the signature
        // separately they can drift, and a session could never be attributed to
        // the browser that started it. Captured from both sides and compared.
        GivenDeviceIsUnknown();

        UserKnownDevice? ledgerRow = null;
        _devicesMock
            .Setup(r => r.UpsertAsync(It.IsAny<UserKnownDevice>(), It.IsAny<CancellationToken>()))
            .Callback<UserKnownDevice, CancellationToken>((d, _) => ledgerRow = d)
            .ReturnsAsync(true);

        UserSession? sessionRow = null;
        _sessionsMock.WritesSignIns((s, _) => sessionRow = s);

        await Sign(deviceId: "device-abc");

        sessionRow.Should().NotBeNull();
        ledgerRow.Should().NotBeNull();
        sessionRow!.DeviceHash.Should().Be(ledgerRow!.DeviceHash);
        sessionRow.DeviceName.Should().Be("Chrome on Windows");
        sessionRow.DeviceId.Should().Be("device-abc");
        sessionRow.DeviceType.Should().Be(DeviceType.Desktop);
    }

    [Fact]
    public async Task DifferentBrowsersOnOneMachineAreDifferentSignatures()
    {
        // The signature covers the browser family as well as the client id, so
        // "device" here means a browser profile — which is why the UI must not
        // promise the row is a machine.
        GivenDeviceIsUnknown();

        var hashes = new List<string>();
        _devicesMock
            .Setup(r => r.UpsertAsync(It.IsAny<UserKnownDevice>(), It.IsAny<CancellationToken>()))
            .Callback<UserKnownDevice, CancellationToken>((d, _) => hashes.Add(d.DeviceHash))
            .ReturnsAsync(true);

        await Sign(ChromeOnWindows, deviceId: "same-id");
        await Sign("Mozilla/5.0 (Windows NT 10.0; rv:121.0) Gecko/20100101 Firefox/121.0",
            deviceId: "same-id");

        hashes.Should().HaveCount(2);
        hashes[0].Should().NotBe(hashes[1]);
    }

    [Fact]
    public async Task AUserAgentLongerThanItsColumnStillProducesASession()
    {
        // The combined "{ua} | DeviceId: {id}" string used to overflow
        // UserAgent's 500 characters and the insert threw. The two halves are
        // separate columns now, and over-long input is truncated rather than
        // rejected. Truncation itself is the repository's job — this asserts the
        // builder hands the row over at all.
        GivenDeviceIsUnknown();

        UserSession? sessionRow = null;
        _sessionsMock.WritesSignIns((s, _) => sessionRow = s);

        await Sign(ChromeOnWindows + new string('x', 600), deviceId: new string('d', 100));

        sessionRow.Should().NotBeNull();
        sessionRow!.DeviceHash.Should().NotBeNullOrEmpty();
    }

    /// <summary>
    /// Reconciling a browser first recorded before the client sent its
    /// identifier on every request.
    ///
    /// The reported defect: registering, then signing out and back in from the
    /// same browser, produced a second browser row and an email announcing it.
    /// The sign-in that completes registration went through verify-email, which
    /// carried no device id, so its signature was built from an empty one; the
    /// next real login sent an id and hashed to something else entirely.
    /// </summary>
    private void GivenLegacyRowIsAdopted() =>
        _devicesMock
            .Setup(r => r.AdoptLegacySignatureAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

    [Fact]
    public async Task ABrowserHeldUnderItsPreHeaderSignature_IsAdoptedWithoutAnAlert()
    {
        GivenDeviceIsUnknown();
        GivenLegacyRowIsAdopted();

        await Sign(deviceId: "device-abc");

        VerifyAlerted(Times.Never());
    }

    [Fact]
    public async Task AdoptionProbesTheEmptyIdSignatureForTheSameBrowserAndOs()
    {
        // The legacy value is what ComputeHash produced with no device id but
        // the same browser and OS. Probing anything else would either miss the
        // row or, worse, adopt a different browser's.
        GivenDeviceIsUnknown();
        GivenLegacyRowIsAdopted();

        var expected = UserKnownDevice.ComputeHash(null, "Chrome", "Windows");
        var current = UserKnownDevice.ComputeHash("device-abc", "Chrome", "Windows");

        await Sign(deviceId: "device-abc");

        _devicesMock.Verify(
            r => r.AdoptLegacySignatureAsync(
                _user.Id, expected, current, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// T5 of OI-305, rule 3: adoption is asked only for rows first seen before the identifier
    /// header shipped, and the builder passes exactly the domain's cutoff. The condition itself
    /// is the repository's (<c>UserKnownDeviceRuleSqlTests</c>; <c>DeviceLedgerRulesTests</c>
    /// for a row on each side of it).
    /// </summary>
    [Fact]
    public async Task TheAdoption_IsAskedOnlyForRowsFirstSeenBeforeTheHeaderShipped()
    {
        GivenDeviceIsUnknown();
        GivenLegacyRowIsAdopted();

        await Sign(deviceId: "device-abc");

        _devicesMock.Verify(
            r => r.AdoptLegacySignatureAsync(
                _user.Id, It.IsAny<string>(), It.IsAny<string>(), UserKnownDevice.IdentifierHeaderShippedAtUtc,
                It.IsAny<CancellationToken>()),
            Times.Once);
        UserKnownDevice.IdentifierHeaderShippedAtUtc.Should().Be(new DateTime(2026, 8, 11, 0, 0, 0, DateTimeKind.Utc));
        UserKnownDevice.IdentifierHeaderShippedAtUtc.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public async Task WithNoDeviceIdThereIsNothingToReconcile()
    {
        // Without an id the current signature already IS the legacy one, so a
        // probe would ask whether the row it is about to create already exists.
        GivenDeviceIsUnknown();

        await Sign(deviceId: null);

        _devicesMock.Verify(
            r => r.AdoptLegacySignatureAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        VerifyAlerted(Times.Once());
    }

    [Fact]
    public async Task NothingToAdopt_StillTreatsTheBrowserAsNewAndAlerts()
    {
        // The probe must not swallow the genuine case it sits in front of.
        GivenDeviceIsUnknown();
        _devicesMock
            .Setup(r => r.AdoptLegacySignatureAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        await Sign(deviceId: "device-abc");

        VerifyAlerted(Times.Once());
    }

    [Fact]
    public async Task ARecognisedBrowserNeverPaysForTheAdoptionProbe()
    {
        // Adoption is a one-time reconciliation on the miss path. Every ordinary
        // sign-in must stay at a single lookup.
        var known = UserKnownDevice.Create(_user.Id, "hash", "Chrome on Windows");
        _devicesMock
            .Setup(r => r.GetAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(known);

        await Sign(deviceId: "device-abc");

        _devicesMock.Verify(
            r => r.AdoptLegacySignatureAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
