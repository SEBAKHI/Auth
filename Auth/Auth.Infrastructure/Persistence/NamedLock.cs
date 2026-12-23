using System.Data;
using Dapper;
using ErrorOr;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// A lock with a name, held by a transaction: whoever asks second for the same name waits until the first has
/// committed or rolled back, then reads what it left.
/// </summary>
/// <remarks>
/// <para>
/// An act takes the owner's lock when it counts the owner's rows to decide, changes all of them, or revokes one of them
/// (OI-341). A lock on the rows themselves does not replace it: it is a set of rows taken one after the other, so two
/// acts of one owner can each hold what the other waits for, and the database fails one of them. A name is one thing.
/// </para>
/// <para>
/// A revocation is among them because it takes two things as well: the row, then its entry in the index of the live
/// ones. An act that changes a row and leaves it live takes no lock, unless it finds the row by an entry that an
/// ending removes, as the move of a browser's signature does (OI-114).
/// </para>
/// <para>
/// A sign-in takes it too, before it writes its session or opens its second step, and so does every act that
/// replaces or removes a password (OI-114): the sign-in looks at the account under the lock
/// (<see cref="AccountLook"/>), so a password replaced meanwhile is seen, or its replacement ends what the
/// sign-in wrote.
/// </para>
/// <para>
/// It is always the first statement of its transaction: a transaction that waits for it holds nothing another one
/// waits for. The statement it protects is a command of its own after it, so it reads what the one before committed.
/// </para>
/// </remarks>
internal static class NamedLock
{
    /// <summary>The name every <see cref="Auth.Domain.Interfaces.Repositories.IAccountAuthorityChange"/> locks.</summary>
    internal const string FullAdministrators = "Auth.FullAdministrators";

    /// <summary>
    /// Released by the commit or the rollback, never left behind. A lock not granted within the timeout (or a
    /// deadlock) is a fault, never a decision: it throws, and nothing has been written.
    /// </summary>
    internal const string Sql = @"
            DECLARE @Result INT;
            EXEC @Result = sp_getapplock
                @Resource = @Resource,
                @LockMode = N'Exclusive',
                @LockOwner = N'Transaction',
                @LockTimeout = 15000;
            IF @Result < 0
                THROW 51000, N'The named lock was not granted.', 1;";

    /// <summary>One name for each owner, a person or an application, whatever the table.</summary>
    internal static string OfOwner(Guid ownerId) => $"Auth.Owner:{ownerId}";

    internal static Task TakeAsync(
        IDbConnection connection, IDbTransaction transaction, string name, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(new CommandDefinition(
            Sql, new { Resource = name }, transaction, cancellationToken: cancellationToken));

    /// <summary>
    /// Runs one act of the owner under the owner's lock, in a transaction of its own, and commits it. An act that
    /// throws leaves nothing.
    /// </summary>
    internal static async Task<T> RunForOwnerAsync<T>(
        IDbConnectionFactory connectionFactory,
        Guid ownerId,
        Func<IDbConnection, IDbTransaction, Task<T>> act,
        CancellationToken cancellationToken)
    {
        // The factory hands back an OPEN connection; opening it again throws.
        using var connection = await connectionFactory.CreateConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        await TakeAsync(connection, transaction, OfOwner(ownerId), cancellationToken);
        var result = await act(connection, transaction);

        transaction.Commit();
        return result;
    }

    /// <summary>
    /// <see cref="RunForOwnerAsync{T}"/> for an act that may refuse: a refusal takes back everything the act wrote.
    /// </summary>
    internal static async Task<ErrorOr<T>> DecideForOwnerAsync<T>(
        IDbConnectionFactory connectionFactory,
        Guid ownerId,
        Func<IDbConnection, IDbTransaction, Task<ErrorOr<T>>> act,
        CancellationToken cancellationToken)
    {
        using var connection = await connectionFactory.CreateConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        await TakeAsync(connection, transaction, OfOwner(ownerId), cancellationToken);
        var decision = await act(connection, transaction);

        if (decision.IsError)
        {
            transaction.Rollback();
        }
        else
        {
            transaction.Commit();
        }

        return decision;
    }
}
