using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.SignInRisk;
using Auth.Domain.Enums;
using static Auth_API.Tests.Authentication.SignInRisk.SignInRiskTestData;

namespace Auth_API.Tests.Authentication.SignInRisk;

/// <summary>
/// S25 PR B (AD5, (5-1), TS2, ARR-0786, ARR-0799): each of the five signals from what was
/// read, unknown wherever the reading could not vouch for it, and the notice rule that decides
/// which sign-ins are unusual. The IP data is a fixed map; the rules are the real ones.
/// </summary>
/// <remarks>
/// Deliberate breaks: compute Dormant from the previous sign-in alone (the session-activity
/// case is red); let an empty baseline answer "new" (the empty-baseline case is red); count a
/// new network alone as unusual (the (5-1) case is red); read <c>BaselineDays</c> raw (the
/// retention clamp case is red).
/// </remarks>
public class SignInRiskEvaluatorTests
{
    private static RiskAssessment Evaluate(Auth.Application.Features.Authentication.SignInRisk.SignInRiskInput input) =>
        Evaluator().Evaluate(input);

    [Fact]
    public void Evaluate_TheUsualPlaceAndDevice_HasNoSignal()
    {
        var assessment = Evaluate(Input(SignIn(Berlin), History(BerlinOther, Berlin)));

        assessment.Present.Should().Be(RiskSignals.None);
        assessment.Unknown.Should().Be(RiskSignals.None);
        assessment.IsAnomalous.Should().BeFalse();
    }

    [Fact]
    public void Evaluate_ANewDevice_IsPresent_AndAloneNotUnusual()
    {
        var assessment = Evaluate(Input(SignIn(Berlin, novelty: DeviceNovelty.New), History(Berlin)));

        assessment.Present.Should().Be(RiskSignals.NewDevice);
        assessment.IsAnomalous.Should().BeFalse("a cleared browser or a new phone is common for honest people");
    }

    [Fact]
    public void Evaluate_ADeviceTheLedgerCouldNotAnswerFor_IsUnknown()
    {
        Evaluate(Input(SignIn(Berlin, novelty: DeviceNovelty.Unknown), History(Berlin)))
            .Unknown.Should().HaveFlag(RiskSignals.NewDevice);
    }

    [Fact]
    public void Evaluate_ANewCountry_IsPresentAndUnusual()
    {
        var assessment = Evaluate(Input(SignIn(Paris), History(Berlin, BerlinMobile)));

        assessment.Present.Should().Be(RiskSignals.NewCountry | RiskSignals.NewNetwork);
        assessment.IsAnomalous.Should().BeTrue();
    }

    [Fact]
    public void Evaluate_ANewNetworkAlone_IsPresentButNotUnusual()
    {
        var assessment = Evaluate(Input(SignIn(BerlinMobile), History(Berlin)));

        assessment.Present.Should().Be(RiskSignals.NewNetwork);
        assessment.IsAnomalous.Should().BeFalse("a new network alone is a phone or a café (5-1)");
    }

    [Fact]
    public void Evaluate_ANewDeviceOnANewNetwork_IsUnusual()
    {
        var assessment = Evaluate(Input(SignIn(BerlinMobile, novelty: DeviceNovelty.New), History(Berlin)));

        assessment.Present.Should().Be(RiskSignals.NewDevice | RiskSignals.NewNetwork);
        assessment.IsAnomalous.Should().BeTrue("(5-1): NewDevice and NewNetwork together");
    }

    [Fact]
    public void Evaluate_AnEmptyBaseline_LeavesTheFirstThreeUnknown()
    {
        var assessment = Evaluate(Input(SignIn(Paris, novelty: DeviceNovelty.New), History()));

        assessment.Unknown.Should().HaveFlag(RiskSignals.NewDevice)
            .And.HaveFlag(RiskSignals.NewCountry)
            .And.HaveFlag(RiskSignals.NewNetwork);
        assessment.Present.Should().Be(RiskSignals.None, "nothing to be new against is not new");
    }

    [Fact]
    public void Evaluate_ABaselineOfPrivateOrUnknownAddressesOnly_LeavesCountryAndNetworkUnknown()
    {
        var assessment = Evaluate(Input(SignIn(Paris), History("10.0.0.5", Nowhere, "garbage")));

        assessment.Unknown.Should().HaveFlag(RiskSignals.NewCountry).And.HaveFlag(RiskSignals.NewNetwork);
        assessment.Unknown.Should().NotHaveFlag(RiskSignals.NewDevice, "the account did sign in before");
    }

    [Theory]
    [InlineData(ClientAddressProvenance.Socket, Paris)]
    [InlineData(ClientAddressProvenance.Gateway, "10.1.2.3")]
    [InlineData(ClientAddressProvenance.Gateway, Nowhere)]
    [InlineData(ClientAddressProvenance.Gateway, null)]
    public void Evaluate_AnAddressThatMayNotBeCompared_LeavesCountryAndNetworkUnknown(
        ClientAddressProvenance provenance, string? address)
    {
        var assessment = Evaluate(Input(SignIn(address, provenance), History(Berlin)));

        assessment.Unknown.Should().HaveFlag(RiskSignals.NewCountry).And.HaveFlag(RiskSignals.NewNetwork);
        assessment.Present.Should().Be(RiskSignals.None, "an unknown place earns neither a signal nor a credit (IP11)");
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void Evaluate_RefusedPasswordsBeforeTheSignIn_AreUnusualFromThree(int failures, bool expected)
    {
        var assessment = Evaluate(Input(SignIn(Berlin), History(failures, Berlin)));

        assessment.Present.HasFlag(RiskSignals.AfterFailures).Should().Be(expected);
        assessment.IsAnomalous.Should().Be(expected);
    }

    [Fact]
    public void Evaluate_AFloodOfRows_RaisesAfterFailures_AndLeavesThePlacesUnknown()
    {
        var assessment = Evaluate(Input(SignIn(Paris), Flood()));

        assessment.Present.Should().Be(RiskSignals.AfterFailures, "a flood of refused attempts is what this signal reports (ARR-0785)");
        assessment.Unknown.Should().HaveFlag(RiskSignals.NewCountry).And.HaveFlag(RiskSignals.NewNetwork).And.HaveFlag(RiskSignals.NewDevice);
        assessment.IsAnomalous.Should().BeTrue();
    }

    [Fact]
    public void Evaluate_AttemptRowsNotRead_LeavesTheFourTheyFeedUnknown_AndDormantStands()
    {
        var assessment = Evaluate(Input(SignIn(Paris, prior: SignInAt.AddDays(-100)), attempts: null));

        assessment.Unknown.Should().Be(
            RiskSignals.NewDevice | RiskSignals.NewCountry | RiskSignals.NewNetwork | RiskSignals.AfterFailures);
        assessment.Present.Should().Be(RiskSignals.Dormant, "the dormancy signal is read apart and survives (ARR-0786)");
    }

    [Fact]
    public void Evaluate_NoAttemptRowForThisSignIn_LeavesEverySignalUnknown()
    {
        // ARR-0799: without its own row the history is not read; a long-quiet account must not
        // come out dormant for want of a reading.
        var assessment = Evaluate(Input(
            SignIn(Paris, noAttemptRow: true, prior: SignInAt.AddDays(-200)), attempts: null));

        assessment.Present.Should().Be(RiskSignals.None);
        assessment.Unknown.Should().Be(
            RiskSignals.NewDevice | RiskSignals.NewCountry | RiskSignals.NewNetwork | RiskSignals.AfterFailures | RiskSignals.Dormant);
    }

    [Fact]
    public void Evaluate_APreviousSignInOlderThanTheWindow_IsDormant()
    {
        var assessment = Evaluate(Input(SignIn(Berlin, prior: SignInAt.AddDays(-100)), History(Berlin)));

        assessment.Present.Should().Be(RiskSignals.Dormant);
        assessment.IsAnomalous.Should().BeTrue();
    }

    [Fact]
    public void Evaluate_AnOldPreviousSignInButASessionActiveToday_IsNotDormant()
    {
        // ARR-0786: a refresh moves a session's activity but writes no sign-in.
        var assessment = Evaluate(Input(
            SignIn(Berlin, prior: SignInAt.AddDays(-100)), History(Berlin), otherActivity: SignInAt.AddHours(-3)));

        assessment.Present.Should().NotHaveFlag(RiskSignals.Dormant);
        assessment.Unknown.Should().NotHaveFlag(RiskSignals.Dormant);
    }

    [Theory]
    [InlineData(10, false)]
    [InlineData(100, true)]
    public void Evaluate_AnAccountThatNeverSignedIn_IsMeasuredFromItsCreation(int createdDaysAgo, bool dormant)
    {
        var signIn = SignIn(Berlin, prior: null, createdAt: SignInAt.AddDays(-createdDaysAgo)) with { PriorLastLoginUtc = null };

        Evaluate(Input(signIn, History())).Present.HasFlag(RiskSignals.Dormant).Should().Be(dormant);
    }

    [Fact]
    public void Evaluate_APreviousSignInThatIsUnknown_LeavesDormantUnknown()
    {
        var assessment = Evaluate(Input(SignIn(Berlin, priorKnown: false), History(Berlin)));

        assessment.Unknown.Should().HaveFlag(RiskSignals.Dormant, "an unknown reading is never 'never'");
        assessment.Present.Should().NotHaveFlag(RiskSignals.Dormant);
    }

    [Fact]
    public void Evaluate_OtherSessionsNotRead_LeavesDormantUnknown()
    {
        var assessment = Evaluate(Input(SignIn(Berlin, prior: SignInAt.AddDays(-100)), History(Berlin), activityKnown: false));

        assessment.Unknown.Should().HaveFlag(RiskSignals.Dormant);
    }

    [Theory]
    [InlineData(30, 29, false)]
    [InlineData(30, 31, true)]
    public void Evaluate_DormancyIsMeasuredAgainstTheWindowItIsGiven(int window, int quietDays, bool dormant)
    {
        var assessment = Evaluate(Input(
            SignIn(Berlin, prior: SignInAt.AddDays(-quietDays)), History(Berlin), dormancyDays: window));

        assessment.Present.HasFlag(RiskSignals.Dormant).Should().Be(dormant);
    }

    [Theory]
    [InlineData(90, 90, 365, 90, 90)]
    [InlineData(365, 365, 30, 30, 30)]
    [InlineData(200, 60, 365, 200, 60)]
    [InlineData(60, 200, 365, 60, 60)]
    [InlineData(5, 9999, 365, 30, 30)]
    public void EffectiveWindows_AreClampedAndNeverLongerThanTheRetention(
        int baselineDays, int dormancyDays, int retention, int expectedBaseline, int expectedDormancy)
    {
        var settings = new RiskSettings { BaselineDays = baselineDays, DormancyDays = dormancyDays };

        settings.EffectiveBaselineDays(retention).Should().Be(expectedBaseline);
        settings.EffectiveDormancyDays(retention).Should().Be(expectedDormancy);
    }
}
