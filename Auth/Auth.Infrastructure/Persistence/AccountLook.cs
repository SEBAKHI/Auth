using System.Data;
using Auth.Domain.Enums;
using Auth.Domain.ValueObjects;
using Dapper;
using ErrorOr;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// The account as it is now, read inside a transaction that holds its owner's lock
/// (<see cref="NamedLock.OfOwner"/>), right before that transaction writes on the strength of an earlier
/// read (OI-114).
/// </summary>
/// <remarks>
/// A password is replaced under the same lock, so what this reads about it holds until the commit.
/// </remarks>
internal static class AccountLook
{
    internal const string Sql = @"
            SELECT [Status], [FailedLoginAttempts] AS [FailedAttempts], [LockoutEndUtc],
                   [LastPasswordChangeUtc] AS [PasswordChangedAt]
            FROM [dbo].[Users]
            WHERE [Id] = @UserId AND [IsDeleted] = 0";

    /// <returns>The account, or null when it is gone.</returns>
    internal static Task<Row?> ReadAsync(
        IDbConnection connection, IDbTransaction transaction, Guid userId, CancellationToken cancellationToken) =>
        connection.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(
            Sql, new { UserId = userId }, transaction, cancellationToken: cancellationToken));

    /// <summary>Asks <paramref name="premise"/> of the account as it is now.</summary>
    internal static async Task<ErrorOr<Success>> JudgeAsync(
        IDbConnection connection,
        IDbTransaction transaction,
        Guid userId,
        SignInPremise premise,
        CancellationToken cancellationToken)
    {
        var now = await ReadAsync(connection, transaction, userId, cancellationToken);

        return premise.Judge(
            now is null ? null : new AccountLockState((UserStatus)now.Status, now.FailedAttempts, now.LockoutEndUtc),
            now?.PasswordChangedAt,
            DateTime.UtcNow);
    }

    internal sealed record Row
    {
        public int Status { get; init; }
        public int FailedAttempts { get; init; }
        public DateTime? LockoutEndUtc { get; init; }
        public DateTime? PasswordChangedAt { get; init; }
    }
}
