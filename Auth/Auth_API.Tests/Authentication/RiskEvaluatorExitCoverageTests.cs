using System.Text.RegularExpressions;
using Match = System.Text.RegularExpressions.Match;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth_API.Tests.Authentication.SignInRisk;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using MediatR;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// S25 (AD1, AD3, AD10, TS1): every completed sign-in records its device, and every platform
/// sign-in, and only a platform sign-in, is handed over for its comparison with the account's
/// history. Both happen inside <c>LoginResponseBuilder.BuildAsync</c>, after the sign-in's
/// rows. This pins who reaches it, read from each caller's source: the nine first-party exits
/// as platform sign-ins (no <c>applicationId</c>), and the code exchange as an application's.
/// </summary>
/// <remarks>
/// <para>
/// The nine first-party exits: password, second-factor completion, provider, email
/// verification, completed registration, account recovery, passkey, sign-in by an emailed
/// code (OI-215, after the card), and the sign-in a new password completes (OI-318). Renamed from <c>DeviceTrackingExitCoverageTests</c> when the
/// comparison joined (PR B).
/// </para>
/// <para>
/// The code exchange reaches the device tracking: D-S25-2 (a), the owner's decision of
/// 2026-12-06, keeps it, under which a sign-in cookie replayed from a browser of another
/// family or system to enter an application raises the notice
/// (<c>ServerSideSignInOriginTests</c> TA3). It is never compared (AD1): it is an
/// application's sign-in.
/// </para>
/// <para>
/// Deliberate breaks: make <c>SignInWithEmailCodeCommandHandler</c> pass an
/// <c>applicationId</c>; publish the sign-in for every caller (drop the
/// <c>applicationId is null</c> guard); publish it before the device step; send the
/// platform sign-in's notice from the builder unconditionally (PR C). Each red.
/// </para>
/// </remarks>
public class RiskEvaluatorExitCoverageTests
{
    private const string PlatformSignIn = "<none>";

    private static readonly Dictionary<string, string> Expected = new()
    {
        ["LoginCommandHandler.cs"] = PlatformSignIn,
        ["VerifyTwoFactorLoginCommandHandler.cs"] = PlatformSignIn,
        ["ExternalLoginCommandHandler.cs"] = PlatformSignIn,
        ["VerifyEmailCommandHandler.cs"] = PlatformSignIn,
        ["CompleteRegistrationCommandHandler.cs"] = PlatformSignIn,
        ["AccountDeletionRecoverer.cs"] = PlatformSignIn,
        ["VerifyPasskeyAssertionCommandHandler.cs"] = PlatformSignIn,
        ["SignInWithEmailCodeCommandHandler.cs"] = PlatformSignIn,
        // OI-318: the sign-in held for a new password records nothing; this one, which gets the
        // session, is the one that is compared.
        ["SignInWithNewPasswordCommandHandler.cs"] = PlatformSignIn,
        // An application's sign-in: the tenth caller, outside the first-party set (AD1).
        ["ExchangeAuthorizationCodeCommandHandler.cs"] = "application.Id",
    };

    private static List<(string Name, string ApplicationId)> Callers()
    {
        var callers = new List<(string, string)>();
        foreach (var (file, source) in ApiSourceScan.ProductionSources())
        {
            if (file.EndsWith("LoginResponseBuilder.cs", StringComparison.Ordinal)
                || !Regex.IsMatch(source, @"\bI?LoginResponseBuilder\b"))
            {
                continue;
            }

            foreach (Match call in Regex.Matches(source, @"\.\s*BuildAsync\s*\("))
            {
                var arguments = BuildAsyncCallersRepairGuardTests.Arguments(source, call.Index + call.Length - 1);
                var argument = Regex.Match(arguments, @"applicationId:\s*([^,]+?)\s*(?:,|$)");
                callers.Add((Path.GetFileName(file), argument.Success ? argument.Groups[1].Value.Trim() : PlatformSignIn));
            }
        }

        return callers;
    }

    private static string BuildMethod()
    {
        var builder = ApiSourceScan.ProductionSources()
            .Single(file => file.File.EndsWith(
                $"Authentication{Path.DirectorySeparatorChar}Common{Path.DirectorySeparatorChar}LoginResponseBuilder.cs",
                StringComparison.Ordinal))
            .Source;
        var build = builder[builder.IndexOf("public async Task<ErrorOr<LoginResponse>> BuildAsync(", StringComparison.Ordinal)..];
        return build[..build.IndexOf("private async Task<(Guid Id, string Token, DateTime ExpiresAt)?> MintIdpSessionAsync", StringComparison.Ordinal)];
    }

    [Fact]
    public void EveryFirstPartyExit_ReachesTheBuilder_AsAPlatformSignIn()
    {
        var callers = Callers();

        callers.Should().HaveCount(10, "nine first-party exits and the code exchange; a new exit is listed here");
        callers.Select(c => c.Name).Should().BeEquivalentTo(Expected.Keys);
        foreach (var (name, applicationId) in callers)
        {
            applicationId.Should().Be(Expected[name], $"{name} decides whether its sign-in is the platform's or an application's");
        }

        callers.Count(c => c.ApplicationId == PlatformSignIn).Should().Be(9);
    }

    [Fact]
    public void TheBuilder_TracksTheDevice_OnceAndAfterTheSuccessRows()
    {
        var build = BuildMethod();

        Regex.Matches(build, @"\bTrackDeviceAsync\(").Should().ContainSingle("one sighting per sign-in");
        var signIn = build.IndexOf("_accountLockout.RecordSignInAsync(", StringComparison.Ordinal);
        // The success row: the first outcome written after the sign-in (the session-limit
        // refusal earlier in the method writes its own, before it).
        var successRow = signIn < 0 ? -1 : build.IndexOf("RecordOutcomeAsync(", signIn, StringComparison.Ordinal);
        var track = build.IndexOf("TrackDeviceAsync(", StringComparison.Ordinal);
        var notice = build.IndexOf("PublishNewDeviceNoticeAsync(", StringComparison.Ordinal);
        signIn.Should().BePositive();
        successRow.Should().BeGreaterThan(signIn, "the success row follows the recorded sign-in");
        track.Should().BeGreaterThan(successRow, "the ledger is written once both success rows are");
        notice.Should().BeGreaterThan(track);
    }

    [Fact]
    public void TheBuilder_HandsOverOnlyAPlatformSignIn_Once_AfterTheDevice_AndLeavesItsNoticeToTheHandOver()
    {
        // S25 PR C (AD7) moved the platform sign-in's notice into the hand-over's handler:
        // the builder sends it itself only when the hand-over failed, and the exchange keeps
        // its own (D-S25-2 (a)). PR B pinned the notice before the hand-over; that order is
        // gone on purpose.
        var build = BuildMethod();

        Regex.Matches(build, @"\bPublishSignInSucceededAsync\(").Should().ContainSingle("one comparison per sign-in");
        var platform = Regex.Match(build,
            @"if \(applicationId is null\)\s*\{(?:\s*//[^\n]*\n)*\s*var handedOver = await PublishSignInSucceededAsync\(");
        platform.Success.Should().BeTrue("only a platform sign-in is compared (AD1); the code exchange is not");
        platform.Index.Should().BeGreaterThan(build.IndexOf("TrackDeviceAsync(", StringComparison.Ordinal),
            "the comparison comes after every row and the device (AD10)");
        Regex.IsMatch(build, @"if \(!handedOver && sighting\.AlertEligible\)\s*\{\s*await PublishNewDeviceNoticeAsync\(")
            .Should().BeTrue("the builder's own notice for a platform sign-in is the fallback of a failed hand-over");
        Regex.IsMatch(build, @"else if \(sighting\.AlertEligible\)\s*\{(?:\s*//[^\n]*\n)*\s*await PublishNewDeviceNoticeAsync\(")
            .Should().BeTrue("the code exchange keeps its notice in the builder (D-S25-2 (a))");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APlatformSignIn_IsHandedOverOnce_WhateverItDoesWithTheIdpSession(bool establishIdpSession)
    {
        var (publisher, published) = Recording();
        var attemptId = Guid.NewGuid();
        var attempts = new Mock<ILoginAttemptRepository>();
        attempts.Setup(a => a.ResolveTwoFactorCeremonyAsync(
                It.IsAny<Guid>(), true, null, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(attemptId);
        var user = TestHelpers.CreateUser(email: "user@example.com");

        var result = await SignInRiskBuilder.Builder(
                publisher, TestHelpers.ClientAddress(SignInRiskTestData.Paris, ClientAddressProvenance.Gateway),
                PriorSignIn.At(SignInRiskTestData.SignInAt.AddDays(-3)), attempts.Object)
            .BuildAsync(user, SignInRiskTestData.Paris, "Firefox/121.0", "browser-1", AuthenticationMethods.Password,
                passwordProven: true, CancellationToken.None, establishIdpSession: establishIdpSession,
                twoFactorChallengeId: Guid.NewGuid());

        result.IsError.Should().BeFalse();
        var signIn = published.OfType<SignInSucceededEvent>().Should().ContainSingle().Subject;
        signIn.UserId.Should().Be(user.Id);
        signIn.TriggeredBy.Should().Be(user.Id, "the account the sign-in proved");
        signIn.CurrentAttemptId.Should().Be(attemptId, "the settled ceremony's own row (AD6)");
        signIn.Provenance.Should().Be(ClientAddressProvenance.Gateway);
        signIn.PriorSignInKnown.Should().BeTrue();
        signIn.SessionId.Should().Be(result.Value.SessionId!.Value, "this sign-in's own session is the one left out");
        signIn.SignInAt.Should().Be(signIn.OccurredAt.UtcDateTime);
    }

    [Fact]
    public async Task APasswordSignIn_HandsOverTheIdOfTheRowItWrote()
    {
        // Most sign-ins settle no two-step ceremony: their success row is inserted, and its id
        // keeps the sign-in's own row out of the history it is compared with. For the failure
        // floor the id is a second guard: that read already stops before the sign-in's own
        // instant ([AttemptedAt] < @SignInAt).
        var (publisher, published) = Recording();
        var written = new List<LoginAttempt>();
        var attempts = new Mock<ILoginAttemptRepository>();
        attempts.Setup(a => a.CreateAsync(It.IsAny<LoginAttempt>(), It.IsAny<CancellationToken>()))
            .Callback<LoginAttempt, CancellationToken>((attempt, _) => written.Add(attempt))
            .Returns(Task.CompletedTask);

        var result = await SignInRiskBuilder.Builder(
                publisher, TestHelpers.ClientAddress(SignInRiskTestData.Paris, ClientAddressProvenance.Gateway),
                PriorSignIn.At(SignInRiskTestData.SignInAt.AddDays(-3)), attempts.Object)
            .BuildAsync(TestHelpers.CreateUser(email: "user@example.com"), SignInRiskTestData.Paris, "Firefox/121.0",
                "browser-1", AuthenticationMethods.Password, passwordProven: true, CancellationToken.None,
                establishIdpSession: false);

        result.IsError.Should().BeFalse();
        var row = written.Should().ContainSingle(a => a.IsSuccess, "one success row per sign-in").Subject;
        published.OfType<SignInSucceededEvent>().Should().ContainSingle()
            .Which.CurrentAttemptId.Should().Be(row.Id, "the row this sign-in wrote is the one its comparison leaves out");
    }

    [Fact]
    public async Task TheCodeExchange_IsNotHandedOver_ButStillTracksTheDeviceAndMayNotify()
    {
        var (publisher, published) = Recording();
        var devices = new Mock<IUserKnownDeviceRepository>();
        devices.Setup(r => r.UpsertAsync(It.IsAny<UserKnownDevice>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await SignInRiskBuilder.Builder(
                publisher, TestHelpers.ClientAddress(SignInRiskTestData.Paris, ClientAddressProvenance.Gateway),
                PriorSignIn.At(SignInRiskTestData.SignInAt.AddDays(-3)), devices: devices.Object)
            .BuildAsync(TestHelpers.CreateUser(email: "user@example.com"), SignInRiskTestData.Paris, "Firefox/121.0", "browser-1",
                AuthenticationMethods.Password, passwordProven: false, CancellationToken.None,
                establishIdpSession: false, applicationId: Guid.NewGuid());

        result.IsError.Should().BeFalse();
        published.OfType<SignInSucceededEvent>().Should().BeEmpty("an application's sign-in is never compared (AD1)");
        devices.Verify(r => r.UpsertAsync(It.IsAny<UserKnownDevice>(), It.IsAny<CancellationToken>()), Times.Once,
            "the exchange keeps its device step (D-S25-2 (a))");
        published.OfType<NewDeviceSignInEvent>().Should().ContainSingle("and its notice");
    }

    [Fact]
    public async Task AnAddressTheCallerPassesThatIsNotTheRequests_IsHandedOverAsSocket()
    {
        var (publisher, published) = Recording();

        await SignInRiskBuilder.Builder(
                publisher, TestHelpers.ClientAddress(SignInRiskTestData.Berlin, ClientAddressProvenance.Gateway),
                PriorSignIn.At(SignInRiskTestData.SignInAt.AddDays(-3)))
            .BuildAsync(TestHelpers.CreateUser(email: "user@example.com"), SignInRiskTestData.Paris, "Firefox/121.0", "browser-1",
                AuthenticationMethods.Password, passwordProven: true, CancellationToken.None);

        published.OfType<SignInSucceededEvent>().Single().Provenance.Should().Be(ClientAddressProvenance.Socket,
            "an address that is not the one the gateway stated is never compared (AD2)");
    }

    private static (IPublisher Publisher, List<INotification> Published) Recording()
    {
        var published = new List<INotification>();
        var publisher = new Mock<IPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<INotification>(), It.IsAny<CancellationToken>()))
            .Callback<INotification, CancellationToken>((notification, _) => published.Add(notification))
            .Returns(Task.CompletedTask);
        return (publisher.Object, published);
    }
}
