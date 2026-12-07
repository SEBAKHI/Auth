using Auth.Domain.Enums;

namespace Auth.Application.Features.Authentication.SignInRisk;

/// <summary>
/// <see cref="RiskSignals.NewDevice"/>: the device ledger did not know this browser. Unknown
/// when the ledger could not answer, or when the account has no platform sign-in in the
/// baseline window to be new against (an empty baseline proves nothing about the device).
/// </summary>
public sealed class NewDeviceRiskRule : IRiskSignalRule
{
    /// <inheritdoc />
    public RiskSignals Signal => RiskSignals.NewDevice;

    /// <inheritdoc />
    public RiskReading Read(SignInRiskContext context) =>
        !context.HasEarlierSignIns || context.SignIn.Novelty == DeviceNovelty.Unknown
            ? RiskReading.Unknown
            : context.SignIn.Novelty == DeviceNovelty.New ? RiskReading.Present : RiskReading.Absent;
}

/// <summary>
/// <see cref="RiskSignals.NewCountry"/>: this sign-in's country is not among the countries of
/// the account's usual public addresses. Unknown when this address may not be compared, its
/// country is not in the data, or no usual address has a known country.
/// </summary>
public sealed class NewCountryRiskRule : IRiskSignalRule
{
    /// <inheritdoc />
    public RiskSignals Signal => RiskSignals.NewCountry;

    /// <inheritdoc />
    public RiskReading Read(SignInRiskContext context) =>
        !context.BaselineRead || context.Current?.CountryCode is not { Length: > 0 } country || context.KnownCountries.Count == 0
            ? RiskReading.Unknown
            : context.KnownCountries.Contains(country) ? RiskReading.Absent : RiskReading.Present;
}

/// <summary>
/// <see cref="RiskSignals.NewNetwork"/>: this sign-in's network (autonomous system) is not
/// among those of the account's usual public addresses. Unknown on the same terms as the
/// country.
/// </summary>
public sealed class NewNetworkRiskRule : IRiskSignalRule
{
    /// <inheritdoc />
    public RiskSignals Signal => RiskSignals.NewNetwork;

    /// <inheritdoc />
    public RiskReading Read(SignInRiskContext context) =>
        !context.BaselineRead || context.Current?.AutonomousSystemNumber is not { } network || context.KnownNetworks.Count == 0
            ? RiskReading.Unknown
            : context.KnownNetworks.Contains(network) ? RiskReading.Absent : RiskReading.Present;
}

/// <summary>
/// <see cref="RiskSignals.AfterFailures"/>: at least <see cref="Threshold"/> refused passwords
/// for the account since its last platform success, within the hour before this sign-in. Also
/// present when the account's rows in the window were too many to search: a flood of refused
/// attempts is itself what this signal reports (ARR-0785). Unknown when the rows were not read.
/// </summary>
public sealed class AfterFailuresRiskRule : IRiskSignalRule
{
    /// <summary>The refused passwords that make the signal.</summary>
    public const int Threshold = 3;

    /// <inheritdoc />
    public RiskSignals Signal => RiskSignals.AfterFailures;

    /// <inheritdoc />
    public RiskReading Read(SignInRiskContext context) => context.Attempts switch
    {
        null => RiskReading.Unknown,
        { Flooded: true } => RiskReading.Present,
        { FailuresAfterFloor: >= Threshold } => RiskReading.Present,
        _ => RiskReading.Absent,
    };
}

/// <summary>
/// <see cref="RiskSignals.Dormant"/>: the account's latest activity before this sign-in is
/// older than the dormancy window. The latest activity is the later of its previous sign-in
/// (its creation, when it never signed in) and the last activity of its other live sessions:
/// a refresh moves a session's activity but writes no sign-in, so a person kept signed in for
/// months is active, not dormant (ARR-0786). This sign-in's own session is never counted.
/// </summary>
/// <remarks>
/// <para>
/// Only live sessions count (the filtered index on <c>UserSessions.UserId</c>): a session that
/// has ended, by sign-out, at the sign-in session's maximum lifetime, by expiry, or on a password
/// change, an eviction or a lock, no longer counts, and the previous sign-in decides. This can
/// only overstate dormancy: when <c>IdentityProvider:IdpSessionLifetimeDays</c> is at or above
/// <c>Risk:DormancyDays</c>, a person who stays signed in until the session's maximum reads as
/// dormant at the next sign-in (ADR 0008 §2).
/// </para>
/// <para>
/// Unknown when the previous sign-in could not be read (never read as "never"), when the
/// other sessions could not be read, or when this sign-in's own attempt row is unknown
/// (ARR-0799).
/// </para>
/// </remarks>
public sealed class DormantRiskRule : IRiskSignalRule
{
    /// <inheritdoc />
    public RiskSignals Signal => RiskSignals.Dormant;

    /// <inheritdoc />
    public RiskReading Read(SignInRiskContext context)
    {
        var signIn = context.SignIn;
        if (signIn.CurrentAttemptId is null || !signIn.PriorSignInKnown || !context.Input.OtherSessionActivityKnown)
        {
            return RiskReading.Unknown;
        }

        var latest = signIn.PriorLastLoginUtc ?? signIn.AccountCreatedAt;
        if (context.Input.OtherSessionActivity is { } activity && activity > latest)
        {
            latest = activity;
        }

        return signIn.SignInAt - latest > TimeSpan.FromDays(context.Input.DormancyDays)
            ? RiskReading.Present
            : RiskReading.Absent;
    }
}
