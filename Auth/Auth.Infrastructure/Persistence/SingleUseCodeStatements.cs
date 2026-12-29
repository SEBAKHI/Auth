using Auth.Domain.Errors;
using Dapper;
using ErrorOr;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// The two statements every single-use code table shares: a reservation taken
/// before a code is checked, and the consumption of a code that matched. One
/// definition, so the conditions that make each of them atomic cannot drift
/// apart between the tables that rely on them.
/// </summary>
/// <remarks>
/// <para>
/// The reservation is the whole point. A count read first and raised after the
/// check only records attempts; every request that read the row before the first
/// raise sees the same count, so a burst of concurrent guesses all pass the cap.
/// Here the cap, the expiry and single use are conditions of the very statement
/// that counts, and a request that is not let through checks nothing.
/// </para>
/// <para>
/// The consumption gives the matched attempt back, so a row at rest counts only
/// the codes that were rejected.
/// </para>
/// <para>
/// Where nobody is signed in, anybody may try codes and ask for new ones, so the reservation also stands under a
/// number for the account's day: the codes that were rejected, summed over all of its rows.
/// </para>
/// <para>
/// The table name is spliced into the text, so the constructor is private: the
/// instances below are the only tables these statements can ever address.
/// </para>
/// <para>
/// A table that holds rows for several purposes names one more condition, which
/// every statement on it carries: the two-factor challenges (S24), whose rows serve a
/// sign-in, an emailed-code enrollment, a recovery or switching the emailed code off,
/// and whose id alone must never let one answer another. Its callers pass
/// <c>@Purpose</c>.
/// </para>
/// </remarks>
internal sealed class SingleUseCodeStatements
{
    internal static readonly SingleUseCodeStatements TwoFactorChallenges = new("TwoFactorChallenges", "[Purpose] = @Purpose");
    internal static readonly SingleUseCodeStatements EmailVerificationTokens = new("EmailVerificationTokens");
    internal static readonly SingleUseCodeStatements AccountDeletionVerifications = new("AccountDeletionVerifications");
    internal static readonly SingleUseCodeStatements OwnershipTransferCodes = new("OwnershipTransferCodes");
    internal static readonly SingleUseCodeStatements TwoFactorBindCodes = new("TwoFactorBindCodes");

    private SingleUseCodeStatements(string table, string? scopeCondition = null)
    {
        var scope = scopeCondition is null
            ? string.Empty
            : $@"
              AND {scopeCondition}";

        Reserve = $@"
            UPDATE [dbo].[{table}] SET
                [AttemptCount] = [AttemptCount] + 1
            OUTPUT inserted.[AttemptCount]
            WHERE [Id] = @Id
              AND [UsedAt] IS NULL
              AND [ExpiresAt] > SYSUTCDATETIME()
              AND [AttemptCount] < @MaxAttempts{scope}";

        Consume = $@"
            UPDATE [dbo].[{table}] SET
                [UsedAt] = SYSUTCDATETIME(),
                [AttemptCount] = [AttemptCount] - 1
            WHERE [Id] = @Id
              AND [UsedAt] IS NULL{scope}";

        WrongInADay = $@"
            SELECT ISNULL(SUM([AttemptCount]), 0)
            FROM [dbo].[{table}] WITH (FORCESEEK ([IX_{table}_UserId] ([UserId])))
            WHERE [UserId] = @UserId
              AND [ExpiresAt] > DATEADD(HOUR, -24, SYSUTCDATETIME())";
    }

    /// <summary>
    /// Counts one attempt on a live row and returns the new count. Parameters:
    /// <c>@Id</c>, <c>@MaxAttempts</c>.
    /// </summary>
    internal string Reserve { get; }

    /// <summary>
    /// Marks an unused row used and gives back the attempt that matched.
    /// Parameter: <c>@Id</c>.
    /// </summary>
    internal string Consume { get; }

    /// <summary>
    /// The rejected codes of one account's day: the attempts on every one of its rows that could still be tried in the
    /// last 24 hours, the used and the expired ones included. By the expiry and not by the creation, so an attempt made
    /// late in a row's life counts for its whole day. For the tables whose codes are checked where nobody is signed in.
    /// Parameter: <c>@UserId</c>.
    /// FORCESEEK reads the account's rows by its index and names it, here and in every other statement that reads or ends
    /// one account's codes in these tables: the condition on [ExpiresAt] fits the index on that column too, which holds
    /// everybody's live codes and is rewritten by each use of one, so a read through it can wait for other accounts and
    /// deadlock with a use.
    /// </summary>
    internal string WrongInADay { get; }

    /// <summary>
    /// Runs <see cref="Reserve"/> on its own connection.
    /// </summary>
    /// <returns>The count including this attempt, or null when nothing may be checked.</returns>
    internal Task<int?> TryReserveAsync(
        IDbConnectionFactory connectionFactory,
        Guid id,
        int maxAttempts,
        CancellationToken cancellationToken) =>
        TryReserveAsync(connectionFactory, id, maxAttempts, scopeParameters: null, cancellationToken);

    /// <summary>
    /// Runs <see cref="Reserve"/> on its own connection, with the parameters of the
    /// table's scope condition (<c>@Purpose</c> for the two-factor challenges).
    /// </summary>
    /// <returns>The count including this attempt, or null when nothing may be checked.</returns>
    internal async Task<int?> TryReserveAsync(
        IDbConnectionFactory connectionFactory,
        Guid id,
        int maxAttempts,
        object? scopeParameters,
        CancellationToken cancellationToken)
    {
        using var connection = await connectionFactory.CreateConnectionAsync(cancellationToken);

        var parameters = new DynamicParameters(new { Id = id, MaxAttempts = maxAttempts });
        if (scopeParameters is not null)
        {
            parameters.AddDynamicParams(scopeParameters);
        }

        return await connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            Reserve,
            parameters,
            cancellationToken: cancellationToken));
    }

    /// <summary>
    /// Runs <see cref="Reserve"/> under the number of the account's day as well: <see cref="WrongInADay"/> first, and
    /// nothing is reserved once it has reached <paramref name="maxWrongPerDay"/>. It counts the account's rows to
    /// decide, so both run under the account's lock (<see cref="NamedLock"/>) and the number holds exactly when codes
    /// arrive together.
    /// </summary>
    /// <returns>
    /// The count including this attempt; <c>EmailVerification.WrongCodeLimitReached</c> when the account's day is full;
    /// <c>EmailVerification.InvalidOrExpiredOtp</c> when this row may not be checked.
    /// </returns>
    internal Task<ErrorOr<int>> TryReserveWithinDayAsync(
        IDbConnectionFactory connectionFactory,
        Guid id,
        Guid userId,
        int maxAttempts,
        int maxWrongPerDay,
        CancellationToken cancellationToken) =>
        NamedLock.DecideForOwnerAsync<int>(
            connectionFactory,
            userId,
            async (connection, transaction) =>
            {
                var wrong = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
                    WrongInADay, new { UserId = userId }, transaction, cancellationToken: cancellationToken));
                if (wrong >= maxWrongPerDay)
                {
                    return EmailVerificationErrors.WrongCodeLimitReached;
                }

                var attempt = await connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
                    Reserve, new { Id = id, MaxAttempts = maxAttempts }, transaction, cancellationToken: cancellationToken));
                return attempt is { } count ? count : EmailVerificationErrors.InvalidOrExpiredOtp;
            },
            cancellationToken);

    /// <summary>
    /// Runs <see cref="Consume"/> on its own connection.
    /// </summary>
    /// <returns>True only for the one caller that consumed the row.</returns>
    internal async Task<bool> TryConsumeAsync(
        IDbConnectionFactory connectionFactory,
        Guid id,
        CancellationToken cancellationToken)
    {
        using var connection = await connectionFactory.CreateConnectionAsync(cancellationToken);

        var consumed = await connection.ExecuteAsync(new CommandDefinition(
            Consume,
            new { Id = id },
            cancellationToken: cancellationToken));

        return consumed == 1;
    }
}
