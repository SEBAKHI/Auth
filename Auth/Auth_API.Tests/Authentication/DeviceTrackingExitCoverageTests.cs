using System.Text.RegularExpressions;
using Match = System.Text.RegularExpressions.Match;
using Auth_API.Tests.Infrastructure;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// S25 PR A (AD1, AD3): every completed sign-in records its device, because the
/// device is recorded inside <c>LoginResponseBuilder.BuildAsync</c>, after the
/// sign-in's rows. This pins who reaches it, read from each caller's source: the
/// eight first-party exits as platform sign-ins (no <c>applicationId</c>), and the
/// code exchange as an application's.
/// </summary>
/// <remarks>
/// <para>
/// The eight first-party exits: password, second-factor completion, provider, email
/// verification, completed registration, account recovery, passkey, and sign-in by
/// an emailed code (OI-215, after the card). PR B renames this to
/// <c>RiskEvaluatorExitCoverageTests</c> when the evaluator joins.
/// </para>
/// <para>
/// The code exchange reaches the same tracking: D-S25-2 (a), the owner's decision of
/// 2026-12-06, keeps it, under which a sign-in cookie replayed from a browser of
/// another family or system to enter an application raises the notice
/// (<c>ServerSideSignInOriginTests</c> TA3); one replayed with the owner's own browser and
/// system in its user agent does not.
/// <c>NewDeviceAlertTests.TheCodeExchange_RecordsTheDeviceAndDecidesTheAlert</c> holds
/// the behaviour.
/// </para>
/// <para>
/// Deliberate break: make <c>SignInWithEmailCodeCommandHandler</c> pass an
/// <c>applicationId</c> (or stop calling the builder). Red.
/// </para>
/// </remarks>
public class DeviceTrackingExitCoverageTests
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
        // An application's sign-in: the ninth caller, outside the first-party set (AD1).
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

    [Fact]
    public void EveryFirstPartyExit_ReachesTheDeviceTracking_AsAPlatformSignIn()
    {
        var callers = Callers();

        callers.Should().HaveCount(9, "eight first-party exits and the code exchange; a new exit is listed here");
        callers.Select(c => c.Name).Should().BeEquivalentTo(Expected.Keys);
        foreach (var (name, applicationId) in callers)
        {
            applicationId.Should().Be(Expected[name], $"{name} decides whether its sign-in is the platform's or an application's");
        }

        callers.Count(c => c.ApplicationId == PlatformSignIn).Should().Be(8);
    }

    [Fact]
    public void TheBuilder_TracksTheDevice_OnceAndAfterTheSuccessRows()
    {
        var builder = ApiSourceScan.ProductionSources()
            .Single(file => file.File.EndsWith(
                $"Authentication{Path.DirectorySeparatorChar}Common{Path.DirectorySeparatorChar}LoginResponseBuilder.cs",
                StringComparison.Ordinal))
            .Source;
        var build = builder[builder.IndexOf("public async Task<ErrorOr<LoginResponse>> BuildAsync(", StringComparison.Ordinal)..];
        build = build[..build.IndexOf("private async Task<(Guid Id, string Token)?> MintIdpSessionAsync", StringComparison.Ordinal)];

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
}
