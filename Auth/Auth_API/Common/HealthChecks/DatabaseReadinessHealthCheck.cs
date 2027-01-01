using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Auth_API.Common.HealthChecks;

/// <summary>
/// Readiness check that proves the database is reachable — once per window,
/// no matter how many callers ask.
/// </summary>
/// <remarks>
/// <para>
/// <c>/ready</c> is reachable without the gateway token, so it is the one
/// place an anonymous, unattributable caller can make this process open a
/// database connection. The stock SQL Server check opened one per request,
/// which meant a burst of free GETs could hold every pooled connection for the
/// probe's five-second timeout and starve sign-in behind it. This check keeps
/// the same probe and the same timeout but adds two things: the result is
/// <b>cached</b> for <see cref="DefaultCacheTtl"/>, and while it is stale only
/// <b>one</b> caller runs the probe — everyone else waits for that result
/// (single-flight). A thousand requests a second therefore cost one connection
/// every five seconds. A failing result is cached the same way, so an outage
/// is not hammered by its own monitors, and it still surfaces within one TTL,
/// which is faster than any monitor polls.
/// </para>
/// <para>
/// The second constructor is the test seam: any probe, any clock.
/// </para>
/// </remarks>
public sealed class DatabaseReadinessHealthCheck : IHealthCheck
{
    /// <summary>How long a probe result is served before the database is asked again.</summary>
    public static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Bounded explicitly: the database is on a remote host, and a probe that
    /// hangs on a network stall is worse than one that reports Degraded.
    /// </summary>
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// A piece of schema the running code depends on, and the query that
    /// answers 1 when the database has it.
    /// </summary>
    public sealed record SchemaExpectation(string Name, string Sql);

    /// <summary>
    /// Schema this build cannot run without. The database is published by hand
    /// from Visual Studio, separately from the API upload, and the two have been
    /// deployed out of order before — the API then fails deep inside a request,
    /// as a 500 with a SQL error in the log, and nothing names the cause.
    /// Reported here as Degraded, which /ready surfaces to the operator before
    /// any user meets the failure. Each entry says which half is missing.
    /// </summary>
    public static readonly IReadOnlyList<SchemaExpectation> SchemaExpectations =
    [
        // Username became the full address, so the column must hold one.
        // COL_LENGTH reports bytes; NVARCHAR(255) is 510.
        new("Users.Username widened to NVARCHAR(255)",
            "SELECT CASE WHEN COL_LENGTH('dbo.Users', 'Username') >= 510 THEN 1 ELSE 0 END"),
        // The pending-registration table: its repository is swept daily and
        // will be written by the registration flow, both of which fail as
        // "Invalid object name" without it.
        new("PendingRegistrations table",
            "SELECT CASE WHEN OBJECT_ID('dbo.PendingRegistrations', 'U') IS NOT NULL THEN 1 ELSE 0 END"),
        // Per-application scopes: every application read selects AllowedScopes,
        // and the authorize, code exchange and refresh paths read and write the
        // granted Scope, so each fails with "Invalid column name" without them.
        new("Applications.AllowedScopes column",
            "SELECT CASE WHEN COL_LENGTH('dbo.Applications', 'AllowedScopes') IS NOT NULL THEN 1 ELSE 0 END"),
        new("AuthorizationCodes.Scope column",
            "SELECT CASE WHEN COL_LENGTH('dbo.AuthorizationCodes', 'Scope') IS NOT NULL THEN 1 ELSE 0 END"),
        new("RefreshTokens.Scope column",
            "SELECT CASE WHEN COL_LENGTH('dbo.RefreshTokens', 'Scope') IS NOT NULL THEN 1 ELSE 0 END"),
        // Pending authorize requests (OI-145): with handles on, the default, every
        // authorize that sends the browser to an accounts page writes a row, and
        // the resume reads it, so sign-in fails with "Invalid object name" without it.
        new("AuthorizationRequests table",
            "SELECT CASE WHEN OBJECT_ID('dbo.AuthorizationRequests', 'U') IS NOT NULL THEN 1 ELSE 0 END"),
        // The presentation hints of a pending request (ui_locales, ui_theme): the
        // insert and the resume read name both columns, so every sign-in that
        // passes through an accounts page fails with "Invalid column name" without
        // them. Each half is named on its own.
        new("AuthorizationRequests.UiLocale column",
            "SELECT CASE WHEN COL_LENGTH('dbo.AuthorizationRequests', 'UiLocale') IS NOT NULL THEN 1 ELSE 0 END"),
        new("AuthorizationRequests.UiTheme column",
            "SELECT CASE WHEN COL_LENGTH('dbo.AuthorizationRequests', 'UiTheme') IS NOT NULL THEN 1 ELSE 0 END"),
        // Organization creation from an application: every application read
        // selects both columns, so every sign-in fails with "Invalid column
        // name" without either one. Each half is named on its own.
        new("Applications.AllowOrganizationCreation column",
            "SELECT CASE WHEN COL_LENGTH('dbo.Applications', 'AllowOrganizationCreation') IS NOT NULL THEN 1 ELSE 0 END"),
        new("Applications.OrganizationCreatorRoleId column",
            "SELECT CASE WHEN COL_LENGTH('dbo.Applications', 'OrganizationCreatorRoleId') IS NOT NULL THEN 1 ELSE 0 END"),
        // The dark-mode application logo: every application read selects it,
        // the public branding of the sign-in pages included.
        new("Applications.LogoUrlDark column",
            "SELECT CASE WHEN COL_LENGTH('dbo.Applications', 'LogoUrlDark') IS NOT NULL THEN 1 ELSE 0 END"),
        // The machine directory consent (OI-202): every application read selects it, so
        // sign-in, the code exchange and the console fail with "Invalid column name" without it.
        new("Applications.AllowMachineOrganizationsRead column",
            "SELECT CASE WHEN COL_LENGTH('dbo.Applications', 'AllowMachineOrganizationsRead') IS NOT NULL THEN 1 ELSE 0 END"),
        // An application's own appearance: every application read selects both columns, the
        // public branding of the sign-in pages included, so sign-in, the code exchange and the
        // console fail with "Invalid column name" without either one. Each half is named on its own.
        new("Applications.Theme column",
            "SELECT CASE WHEN COL_LENGTH('dbo.Applications', 'Theme') IS NOT NULL THEN 1 ELSE 0 END"),
        new("Applications.ThemeEnabled column",
            "SELECT CASE WHEN COL_LENGTH('dbo.Applications', 'ThemeEnabled') IS NOT NULL THEN 1 ELSE 0 END"),
        // An application's resource address (OI-293 P1): every application read selects it, and
        // the pending request of every sign-in through an accounts page writes its resource, so
        // sign-in, both token grants and the console fail with "Invalid column name" without them.
        // Each half is named on its own.
        new("Applications.ResourceUri column",
            "SELECT CASE WHEN COL_LENGTH('dbo.Applications', 'ResourceUri') IS NOT NULL THEN 1 ELSE 0 END"),
        new("AuthorizationRequests.Resource column",
            "SELECT CASE WHEN COL_LENGTH('dbo.AuthorizationRequests', 'Resource') IS NOT NULL THEN 1 ELSE 0 END"),
        // Delegated access between applications (OI-293): the application page's delegated-access
        // list and its switches read and write it, so they fail with "Invalid object name" without it.
        new("ApplicationDelegationGrants table",
            "SELECT CASE WHEN OBJECT_ID('dbo.ApplicationDelegationGrants', 'U') IS NOT NULL THEN 1 ELSE 0 END"),
        // A delegation pair's rate limit (OI-309): every token exchange reads it with the pair, and
        // the delegated-access list and its switches read and write it, so every exchange, the list
        // and opening fail with "Invalid column name" without it.
        new("ApplicationDelegationGrants.RequestsPerMinutePerPerson column",
            "SELECT CASE WHEN COL_LENGTH('dbo.ApplicationDelegationGrants', 'RequestsPerMinutePerPerson') IS NOT NULL THEN 1 ELSE 0 END"),
        // The default role for new members (OI-293 P3): every application read selects the column,
        // so sign-in, both token grants and the console fail with "Invalid column name" without it;
        // and both grants read the table at every entry into an application that names a role.
        // Each half is named on its own.
        new("Applications.DefaultMemberRoleId column",
            "SELECT CASE WHEN COL_LENGTH('dbo.Applications', 'DefaultMemberRoleId') IS NOT NULL THEN 1 ELSE 0 END"),
        new("ApplicationDefaultRoleGrants table",
            "SELECT CASE WHEN OBJECT_ID('dbo.ApplicationDefaultRoleGrants', 'U') IS NOT NULL THEN 1 ELSE 0 END"),
        // The panel of an application's sign-in pages (OI-348): every application read selects
        // both columns, the public branding included, so sign-in, both token grants and the console
        // fail with "Invalid column name" without either one. Each is named on its own.
        new("Applications.LoginPanelShown column",
            "SELECT CASE WHEN COL_LENGTH('dbo.Applications', 'LoginPanelShown') IS NOT NULL THEN 1 ELSE 0 END"),
        new("Applications.LoginPlatformLogoShown column",
            "SELECT CASE WHEN COL_LENGTH('dbo.Applications', 'LoginPlatformLogoShown') IS NOT NULL THEN 1 ELSE 0 END"),
        // An application's tab icon (OI-353): every application read selects it, the public
        // branding included, and the upload sweep names it, so the same fail without it.
        new("Applications.FaviconUrl column",
            "SELECT CASE WHEN COL_LENGTH('dbo.Applications', 'FaviconUrl') IS NOT NULL THEN 1 ELSE 0 END"),
        // The consent page (OI-293 P5): every sign-in to an application that acts for its users
        // reads it, its page writes it, and every token exchange reads it, so those fail with
        // "Invalid object name" without it.
        new("DelegationConsents table",
            "SELECT CASE WHEN OBJECT_ID('dbo.DelegationConsents', 'U') IS NOT NULL THEN 1 ELSE 0 END"),
        // Saved views of the Users page: the page works without them, but its views cannot be
        // read or saved.
        new("UserListViews table",
            "SELECT CASE WHEN OBJECT_ID('dbo.UserListViews', 'U') IS NOT NULL THEN 1 ELSE 0 END"),
        // The platform appearance: the anonymous branding read selects it, so
        // without it every page of both apps loses its branding.
        new("PlatformSettings.Theme column",
            "SELECT CASE WHEN COL_LENGTH('dbo.PlatformSettings', 'Theme') IS NOT NULL THEN 1 ELSE 0 END"),
        // Sign-in page designs: both branding reads ask which design a page shows, so without
        // the table every sign-in page of both apps loses its branding, not only its panel.
        new("LoginDesigns table",
            "SELECT CASE WHEN OBJECT_ID('dbo.LoginDesigns', 'U') IS NOT NULL THEN 1 ELSE 0 END"),
        // Email layout card colours: every layout read selects all four, so without them
        // every email send fails at layout resolution and the console's layout pages fail.
        new("NotificationLayouts.DraftCardColorLight column",
            "SELECT CASE WHEN COL_LENGTH('dbo.NotificationLayouts', 'DraftCardColorLight') IS NOT NULL THEN 1 ELSE 0 END"),
        new("NotificationLayouts.DraftCardColorDark column",
            "SELECT CASE WHEN COL_LENGTH('dbo.NotificationLayouts', 'DraftCardColorDark') IS NOT NULL THEN 1 ELSE 0 END"),
        new("NotificationLayouts.PublishedCardColorLight column",
            "SELECT CASE WHEN COL_LENGTH('dbo.NotificationLayouts', 'PublishedCardColorLight') IS NOT NULL THEN 1 ELSE 0 END"),
        new("NotificationLayouts.PublishedCardColorDark column",
            "SELECT CASE WHEN COL_LENGTH('dbo.NotificationLayouts', 'PublishedCardColorDark') IS NOT NULL THEN 1 ELSE 0 END"),
        // Machine credentials (OI-128): the console's machine-key section reads
        // the first, the client_credentials grant reads the first and writes the
        // second, and the daily sweep empties the second.
        new("ApplicationMachineKeys table",
            "SELECT CASE WHEN OBJECT_ID('dbo.ApplicationMachineKeys', 'U') IS NOT NULL THEN 1 ELSE 0 END"),
        new("ClientAssertionJtis table",
            "SELECT CASE WHEN OBJECT_ID('dbo.ClientAssertionJtis', 'U') IS NOT NULL THEN 1 ELSE 0 END"),
        // "Stay signed in" (OI-154): every IdP session read and write names the
        // first two, so authorize, end-session and every sign-in's SSO fail without
        // them; the code exchange and every refresh write the last two, the refresh
        // through sp_CreateRefreshToken's new parameter. The parameter is probed on
        // its own: a publish that added the columns and stopped before altering the
        // procedure fails every sign-in and every rotation.
        new("IdpSessions.IsPersistent column",
            "SELECT CASE WHEN COL_LENGTH('dbo.IdpSessions', 'IsPersistent') IS NOT NULL THEN 1 ELSE 0 END"),
        new("IdpSessions.LastActivityAt column",
            "SELECT CASE WHEN COL_LENGTH('dbo.IdpSessions', 'LastActivityAt') IS NOT NULL THEN 1 ELSE 0 END"),
        new("AuthorizationCodes.IdpSessionId column",
            "SELECT CASE WHEN COL_LENGTH('dbo.AuthorizationCodes', 'IdpSessionId') IS NOT NULL THEN 1 ELSE 0 END"),
        new("RefreshTokens.IdpSessionId column",
            "SELECT CASE WHEN COL_LENGTH('dbo.RefreshTokens', 'IdpSessionId') IS NOT NULL THEN 1 ELSE 0 END"),
        new("sp_CreateRefreshToken.@IdpSessionId parameter",
            "SELECT CASE WHEN EXISTS (SELECT 1 FROM sys.parameters WHERE [object_id] = OBJECT_ID('dbo.sp_CreateRefreshToken', 'P') AND [name] = '@IdpSessionId') THEN 1 ELSE 0 END"),
        // Post-logout returns (OI-151): every single-application read loads the
        // list (authorize, the code exchange, every relying-party refresh,
        // end-session, public branding, the console), so all of them fail with
        // "Invalid object name" without it.
        new("ApplicationPostLogoutRedirectUris table",
            "SELECT CASE WHEN OBJECT_ID('dbo.ApplicationPostLogoutRedirectUris', 'U') IS NOT NULL THEN 1 ELSE 0 END"),
        // Server-side applications (OI-171): every single-application read loads the
        // server-side list, as it loads the post-logout one; every key read selects
        // Purpose; the authorize and exchange paths write and read the code's flag, and
        // every sign-in and rotation passes the refresh token's through
        // sp_CreateRefreshToken's new parameter, probed on its own for the reason above.
        new("ApplicationConfidentialRedirectUris table",
            "SELECT CASE WHEN OBJECT_ID('dbo.ApplicationConfidentialRedirectUris', 'U') IS NOT NULL THEN 1 ELSE 0 END"),
        new("ApplicationMachineKeys.Purpose column",
            "SELECT CASE WHEN COL_LENGTH('dbo.ApplicationMachineKeys', 'Purpose') IS NOT NULL THEN 1 ELSE 0 END"),
        new("AuthorizationCodes.RequiresClientAuthentication column",
            "SELECT CASE WHEN COL_LENGTH('dbo.AuthorizationCodes', 'RequiresClientAuthentication') IS NOT NULL THEN 1 ELSE 0 END"),
        new("RefreshTokens.RequiresClientAuthentication column",
            "SELECT CASE WHEN COL_LENGTH('dbo.RefreshTokens', 'RequiresClientAuthentication') IS NOT NULL THEN 1 ELSE 0 END"),
        new("sp_CreateRefreshToken.@RequiresClientAuthentication parameter",
            "SELECT CASE WHEN EXISTS (SELECT 1 FROM sys.parameters WHERE [object_id] = OBJECT_ID('dbo.sp_CreateRefreshToken', 'P') AND [name] = '@RequiresClientAuthentication') THEN 1 ELSE 0 END"),
        // The person's browser on a code (OI-178): authorize writes all three, every
        // code read selects the two on AuthorizationCodes, and every IdP session read
        // and sign-in names the third. Without them authorize and the exchange answer
        // 500 ("Invalid column name"), and every sign-in silently starts no single
        // sign-on session.
        new("AuthorizationCodes.UserAgent column",
            "SELECT CASE WHEN COL_LENGTH('dbo.AuthorizationCodes', 'UserAgent') IS NOT NULL THEN 1 ELSE 0 END"),
        new("AuthorizationCodes.DeviceId column",
            "SELECT CASE WHEN COL_LENGTH('dbo.AuthorizationCodes', 'DeviceId') IS NOT NULL THEN 1 ELSE 0 END"),
        new("IdpSessions.DeviceId column",
            "SELECT CASE WHEN COL_LENGTH('dbo.IdpSessions', 'DeviceId') IS NOT NULL THEN 1 ELSE 0 END"),
        // The emailed second factor (S24): every read of a two-factor row selects the
        // four TwoFactorAuth columns, and every challenge read and write names the
        // four TwoFactorChallenges ones. Without any one of them these answer 500
        // ("Invalid column name"): GET users/me and users/{id}, the dashboard's user
        // totals, 2fa/status, every two-factor sign-in, setup and recovery, and an
        // administrator's two-factor reset; a password reset completes but logs that
        // the emailed code's lock was not cleared. A deploy stops while /ready says
        // Degraded: the DACPAC goes first.
        new("TwoFactorAuth.EmailCodeEnabledAt column",
            "SELECT CASE WHEN COL_LENGTH('dbo.TwoFactorAuth', 'EmailCodeEnabledAt') IS NOT NULL THEN 1 ELSE 0 END"),
        new("TwoFactorAuth.EmailFailedAttempts column",
            "SELECT CASE WHEN COL_LENGTH('dbo.TwoFactorAuth', 'EmailFailedAttempts') IS NOT NULL THEN 1 ELSE 0 END"),
        new("TwoFactorAuth.EmailLockedUntil column",
            "SELECT CASE WHEN COL_LENGTH('dbo.TwoFactorAuth', 'EmailLockedUntil') IS NOT NULL THEN 1 ELSE 0 END"),
        new("TwoFactorAuth.RecoveryCodesQualified column",
            "SELECT CASE WHEN COL_LENGTH('dbo.TwoFactorAuth', 'RecoveryCodesQualified') IS NOT NULL THEN 1 ELSE 0 END"),
        new("TwoFactorChallenges.EmailCodeHash column",
            "SELECT CASE WHEN COL_LENGTH('dbo.TwoFactorChallenges', 'EmailCodeHash') IS NOT NULL THEN 1 ELSE 0 END"),
        new("TwoFactorChallenges.EmailCodeSentAt column",
            "SELECT CASE WHEN COL_LENGTH('dbo.TwoFactorChallenges', 'EmailCodeSentAt') IS NOT NULL THEN 1 ELSE 0 END"),
        new("TwoFactorChallenges.EmailCodeSendCount column",
            "SELECT CASE WHEN COL_LENGTH('dbo.TwoFactorChallenges', 'EmailCodeSendCount') IS NOT NULL THEN 1 ELSE 0 END"),
        new("TwoFactorChallenges.Purpose column",
            "SELECT CASE WHEN COL_LENGTH('dbo.TwoFactorChallenges', 'Purpose') IS NOT NULL THEN 1 ELSE 0 END"),
        // A proof of the person inside a session: without them a sign-in and a change on a recent
        // session still work, and every change on an older session, and every proof, answers 500
        // ("Invalid column name"). A deploy stops while /ready says Degraded: the DACPAC goes first.
        new("UserSessions.LastProofAt column",
            "SELECT CASE WHEN COL_LENGTH('dbo.UserSessions', 'LastProofAt') IS NOT NULL THEN 1 ELSE 0 END"),
        new("UserSessions.LastProofMethods column",
            "SELECT CASE WHEN COL_LENGTH('dbo.UserSessions', 'LastProofMethods') IS NOT NULL THEN 1 ELSE 0 END"),
    ];

    private readonly Func<CancellationToken, Task<HealthCheckResult>> _probe;
    private readonly TimeSpan _ttl;
    private readonly Func<DateTimeOffset> _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);

    // One immutable pair swapped atomically, so a reader never sees a fresh
    // timestamp beside a stale result.
    private volatile CachedResult? _cached;

    private sealed record CachedResult(HealthCheckResult Result, DateTimeOffset At);

    public DatabaseReadinessHealthCheck(string connectionString)
        : this(cancellationToken => ProbeAsync(connectionString, cancellationToken), DefaultCacheTtl, () => DateTimeOffset.UtcNow)
    {
    }

    public DatabaseReadinessHealthCheck(
        Func<CancellationToken, Task<HealthCheckResult>> probe,
        TimeSpan ttl,
        Func<DateTimeOffset> clock)
    {
        _probe = probe;
        _ttl = ttl;
        _clock = clock;
    }

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        if (TryGetFresh(out var cached))
        {
            return cached;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            // Someone else may have probed while this caller waited at the gate.
            if (TryGetFresh(out cached))
            {
                return cached;
            }

            var result = await _probe(cancellationToken);
            _cached = new CachedResult(result, _clock());
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool TryGetFresh(out HealthCheckResult result)
    {
        var snapshot = _cached;
        if (snapshot is not null && _clock() - snapshot.At < _ttl)
        {
            result = snapshot.Result;
            return true;
        }

        result = default;
        return false;
    }

    private static async Task<HealthCheckResult> ProbeAsync(string connectionString, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeTimeout);

        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(timeout.Token);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            await command.ExecuteScalarAsync(timeout.Token);

            foreach (var expectation in SchemaExpectations)
            {
                command.CommandText = expectation.Sql;
                var shortfall = SchemaShortfall(expectation, await command.ExecuteScalarAsync(timeout.Token));
                if (shortfall is { } degraded)
                {
                    return degraded;
                }
            }

            return HealthCheckResult.Healthy("Database is reachable.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Degraded($"Database probe timed out after {ProbeTimeout.TotalSeconds:0} seconds.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Degraded("Database is not reachable.", ex);
        }
    }

    /// <summary>
    /// Turns one expectation's answer into the Degraded result, or null when
    /// the schema is there. Separate from the probe so the interpretation is
    /// testable without a database.
    /// </summary>
    /// <remarks>
    /// /ready answers without the gateway token, so the public description says
    /// only that the schema is behind. Which object is missing rides on the
    /// exception, which the JSON formatter emits only when
    /// HealthChecks:ExposeErrorDetails is on and the health service logs at
    /// Warning either way — the operator reads it there, the anonymous prober
    /// does not.
    /// </remarks>
    public static HealthCheckResult? SchemaShortfall(SchemaExpectation expectation, object? answer)
    {
        var present = answer is int i ? i == 1 : answer is long l && l == 1;
        return present
            ? null
            : HealthCheckResult.Degraded(
                "Database schema is behind this build. Publish Auth_DB before this API.",
                new InvalidOperationException($"{expectation.Name} is missing."));
    }
}
