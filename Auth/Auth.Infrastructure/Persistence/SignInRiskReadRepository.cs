using System.Data;
using Auth.Domain.Constants;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Authentication;
using Dapper;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of the reads behind a sign-in's comparison with the account's
/// history (S25, AD6, ARR-0785, ARR-0786).
/// </summary>
/// <remarks>
/// <para>
/// Every read takes the caller's deadline twice: to open the connection and on the command.
/// No command timeout is set: the deadline is the one budget, and a timeout of the command's
/// own would only be a second, longer clock.
/// </para>
/// <para>
/// The times go as <c>DATETIME2</c>: Dapper's default for a <see cref="DateTime"/> is
/// <c>DATETIME</c>, which rounds to a 300th of a second and can move a bound across a row.
/// </para>
/// </remarks>
public class SignInRiskReadRepository : ISignInRiskReadRepository
{
    // Live sessions only: IX_UserSessions_UserId is filtered on EndedAt IS NULL, and without
    // that predicate the read would scan the whole table on every sign-in. A session ended by
    // sign-out no longer counts; the previous sign-in still does.
    internal const string OtherSessionActivitySql = @"
SELECT MAX([LastActivityAt])
FROM [dbo].[UserSessions]
WHERE [UserId] = @UserId
  AND [EndedAt] IS NULL
  AND [Id] <> @ExcludedSessionId;";

    // One round trip. (0) The window's rows are counted from IX_LoginAttempts_UserId
    // (UserId, AttemptedAt DESC) alone, capped one above the threshold: no key lookup, so a
    // flood of refused rows costs an index range and nothing more. Above the threshold
    // nothing else runs. (1) Refused passwords after the floor: the later of an hour before
    // this sign-in and the account's last platform success before it (a concurrent sign-in
    // of the same account does not move the floor). (2) The distinct addresses of
    // the latest 500 platform successes in the window, newest first. This sign-in's own row
    // is excluded from all three reads that look at rows' contents.
    internal const string AttemptEvidenceSql = @"
DECLARE @Rows INT = (
    SELECT COUNT(*) FROM (
        SELECT TOP (@CountCap) 1 AS [x]
        FROM [dbo].[LoginAttempts]
        WHERE [UserId] = @UserId
          AND [AttemptedAt] >= @Since
          AND [AttemptedAt] < @SignInAt) w);

SELECT @Rows;

IF @Rows <= @FloodThreshold
BEGIN
    SELECT COUNT(*) FROM (
        SELECT TOP (3) 1 AS [x]
        FROM [dbo].[LoginAttempts]
        WHERE [UserId] = @UserId
          AND [Id] <> @CurrentAttemptId
          AND [AttemptedAt] < @SignInAt
          AND [FailureReason] IN (@InvalidPassword, @AccountLocked, @SourceLocked)
          AND [AttemptedAt] > (
              SELECT ISNULL(MAX([AttemptedAt]), @FailSince)
              FROM [dbo].[LoginAttempts]
              WHERE [UserId] = @UserId
                AND [IsSuccessful] = 1
                AND [ApplicationId] IS NULL
                AND [Id] <> @CurrentAttemptId
                AND [AttemptedAt] >= @FailSince
                AND [AttemptedAt] < @SignInAt)) f;

    SELECT TOP (200) r.[IpAddress]
    FROM (
        SELECT TOP (500) [IpAddress], [AttemptedAt]
        FROM [dbo].[LoginAttempts]
        WHERE [UserId] = @UserId
          AND [IsSuccessful] = 1
          AND [ApplicationId] IS NULL
          AND [Id] <> @CurrentAttemptId
          AND [AttemptedAt] >= @Since
          AND [AttemptedAt] < @SignInAt
        ORDER BY [AttemptedAt] DESC) r
    GROUP BY r.[IpAddress]
    ORDER BY MAX(r.[AttemptedAt]) DESC;
END";

    private readonly IDbConnectionFactory _connectionFactory;

    public SignInRiskReadRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task<DateTime?> GetLatestOtherSessionActivityAsync(
        Guid userId,
        Guid excludedSessionId,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await connection.ExecuteScalarAsync<DateTime?>(new CommandDefinition(
            OtherSessionActivitySql,
            new { UserId = userId, ExcludedSessionId = excludedSessionId },
            cancellationToken: cancellationToken));
    }

    /// <inheritdoc />
    public async Task<SignInAttemptEvidence> GetAttemptEvidenceAsync(
        SignInAttemptQuery query,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var parameters = new DynamicParameters();
        parameters.Add("UserId", query.UserId);
        parameters.Add("CurrentAttemptId", query.CurrentAttemptId);
        parameters.Add("SignInAt", query.SignInAt, DbType.DateTime2);
        parameters.Add("Since", query.BaselineSince, DbType.DateTime2);
        parameters.Add("FailSince", query.FailuresSince, DbType.DateTime2);
        parameters.Add("FloodThreshold", query.FloodThreshold);
        parameters.Add("CountCap", query.FloodThreshold + 1);
        // The handlers write these three from the same constants: a retyped literal here
        // would silently zero the signal (LoginAttempts.sql).
        parameters.Add("InvalidPassword", LoginFailureReasons.InvalidPassword);
        parameters.Add("AccountLocked", LoginFailureReasons.AccountLocked);
        parameters.Add("SourceLocked", LoginFailureReasons.SourceLocked);

        using var results = await connection.QueryMultipleAsync(new CommandDefinition(
            AttemptEvidenceSql, parameters, cancellationToken: cancellationToken));

        var rows = await results.ReadSingleAsync<int>();
        if (rows > query.FloodThreshold)
        {
            return new SignInAttemptEvidence(rows, Flooded: true, FailuresAfterFloor: 0, BaselineAddresses: []);
        }

        var failures = await results.ReadSingleAsync<int>();
        var addresses = (await results.ReadAsync<string>()).ToList();
        return new SignInAttemptEvidence(rows, Flooded: false, failures, addresses);
    }
}
