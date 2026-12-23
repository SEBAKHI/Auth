using System.Data;
using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using Dapper;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of the known-device repository.
/// </summary>
public class UserKnownDeviceRepository : IUserKnownDeviceRepository
{
    private const string SelectColumns =
        "[Id], [UserId], [DeviceHash], [DeviceName], [FirstSeenAt], [LastSeenAt], [LastAlertSentAt]";

    private readonly IDbConnectionFactory _connectionFactory;

    public UserKnownDeviceRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task<UserKnownDevice?> GetAsync(
        Guid userId,
        string deviceHash,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var dto = await connection.QueryFirstOrDefaultAsync<UserKnownDeviceDto>($@"
            SELECT {SelectColumns}
            FROM [dbo].[UserKnownDevices]
            WHERE [UserId] = @UserId AND [DeviceHash] = @DeviceHash",
            new { UserId = userId, DeviceHash = deviceHash });

        return dto?.ToEntity();
    }

    /// <inheritdoc />
    public async Task<DateTime?> GetLastAlertAtAsync(Guid userId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await connection.ExecuteScalarAsync<DateTime?>(@"
            SELECT MAX([LastAlertSentAt])
            FROM [dbo].[UserKnownDevices]
            WHERE [UserId] = @UserId",
            new { UserId = userId });
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<UserKnownDevice>> GetForUserAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var rows = await connection.QueryAsync<UserKnownDeviceDto>($@"
            SELECT {SelectColumns}
            FROM [dbo].[UserKnownDevices]
            WHERE [UserId] = @UserId
            ORDER BY [LastSeenAt] DESC, [Id]",
            new { UserId = userId });

        return rows.Select(r => r.ToEntity()).ToList().AsReadOnly();
    }

    /// <inheritdoc />
    public async Task<UserKnownDevice?> GetByIdAsync(
        Guid userId,
        Guid deviceId,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var dto = await connection.QueryFirstOrDefaultAsync<UserKnownDeviceDto>($@"
            SELECT {SelectColumns}
            FROM [dbo].[UserKnownDevices]
            WHERE [Id] = @Id AND [UserId] = @UserId",
            new { Id = deviceId, UserId = userId });

        return dto?.ToEntity();
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(
        Guid userId,
        Guid deviceId,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // The UserId predicate is the authorization check, not a convenience:
        // it must be impossible to delete another user's row by guessing an id.
        //
        // The entry of the person's index first, and exclusive from the start (OI-114): a
        // sign-in of the same browser takes that entry and then the row, and a delete that
        // took the row first would meet it halfway, where the database stops one of the two.
        var affected = await connection.ExecuteAsync(@"
            DELETE d
            FROM [dbo].[UserKnownDevices] d WITH (XLOCK, INDEX ([UQ_UserKnownDevices_UserDevice]))
            WHERE d.[UserId] = @UserId AND d.[Id] = @Id",
            new { Id = deviceId, UserId = userId });

        return affected > 0;
    }

    /// <inheritdoc />
    public async Task<bool> AdoptLegacySignatureAsync(
        Guid userId,
        string legacyHash,
        string currentHash,
        DateTime firstSeenBefore,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);
        // CreateConnectionAsync hands back an open connection; opening it again
        // throws, and the failure surfaces far from here.
        using var transaction = connection.BeginTransaction();

        // The person's lock first (OI-114): the last statement below takes a session's entry in the
        // index of the person's browsers and then its row, and an ending takes the two the other way round.
        await NamedLock.TakeAsync(connection, transaction, NamedLock.OfOwner(userId), cancellationToken);

        var parameters = new DynamicParameters();
        parameters.Add("UserId", userId);
        parameters.Add("LegacyHash", legacyHash);
        parameters.Add("CurrentHash", currentHash);
        // DATETIME2, as the column is: Dapper's default DATETIME would round the cutoff.
        parameters.Add("FirstSeenBefore", firstSeenBefore, DbType.DateTime2);

        // Only a row first seen before the identifier header shipped (OI-305, rule 3).
        // The probe, the DELETE and the UPDATE all carry the condition, so the decision
        // and the write agree inside the transaction.
        var legacyExists = await connection.ExecuteScalarAsync<bool>(@"
            SELECT CAST(CASE WHEN EXISTS (
                SELECT 1 FROM [dbo].[UserKnownDevices]
                WHERE [UserId] = @UserId AND [DeviceHash] = @LegacyHash
                  AND [FirstSeenAt] < @FirstSeenBefore
            ) THEN 1 ELSE 0 END AS BIT)",
            parameters, transaction);

        if (!legacyExists)
        {
            transaction.Rollback();
            return false;
        }

        // Renaming onto a signature the user already has would violate
        // UQ_UserKnownDevices_UserDevice. Both branches converge on one row for
        // the browser, which is the point.
        var currentExists = await connection.ExecuteScalarAsync<bool>(@"
            SELECT CAST(CASE WHEN EXISTS (
                SELECT 1 FROM [dbo].[UserKnownDevices]
                WHERE [UserId] = @UserId AND [DeviceHash] = @CurrentHash
            ) THEN 1 ELSE 0 END AS BIT)",
            parameters, transaction);

        int moved;
        if (currentExists)
        {
            moved = await connection.ExecuteAsync(@"
                DELETE FROM [dbo].[UserKnownDevices]
                WHERE [UserId] = @UserId AND [DeviceHash] = @LegacyHash
                  AND [FirstSeenAt] < @FirstSeenBefore",
                parameters, transaction);
        }
        else
        {
            // Renamed rather than replaced, so FirstSeenAt keeps saying when this
            // browser was actually first seen.
            moved = await connection.ExecuteAsync(@"
                UPDATE [dbo].[UserKnownDevices]
                SET [DeviceHash] = @CurrentHash
                WHERE [UserId] = @UserId AND [DeviceHash] = @LegacyHash
                  AND [FirstSeenAt] < @FirstSeenBefore",
                parameters, transaction);
        }

        // The write is the answer, not the probe: a concurrent adoption of the same
        // browser, or "forget this device", can take the older row between the two.
        // Nothing moved means nothing was adopted, so the caller treats the browser
        // as it would any other: an existing current row is refreshed in silence, and
        // a missing one is a new device.
        if (moved == 0)
        {
            transaction.Rollback();
            return false;
        }

        // Sessions filed under the old signature follow the row, or they would
        // drop into the unattributed bucket the moment the row moved. The live ones
        // alone: nothing reads the signature of a session that has ended, and the
        // index of a person's browsers holds live rows only, so without the condition
        // the statement reads everyone's sessions (OI-114). The hint names the person
        // alone: the signature is CHAR and arrives as NVARCHAR, which the database cannot
        // seek by, and it refuses a statement whose hint asks it to.
        await connection.ExecuteAsync(@"
            UPDATE s
            SET [DeviceHash] = @CurrentHash
            FROM [dbo].[UserSessions] s WITH (FORCESEEK ([IX_UserSessions_DeviceHash] ([UserId])))
            WHERE s.[UserId] = @UserId AND s.[DeviceHash] = @LegacyHash AND s.[EndedAt] IS NULL",
            parameters, transaction);

        transaction.Commit();
        return true;
    }

    /// <inheritdoc />
    public async Task<bool> UpsertAsync(UserKnownDevice device, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // UPDATE-then-INSERT rather than MERGE: two sign-ins from the same
        // device can race, and the loser must land as an update instead of
        // violating UQ_UserKnownDevices_UserDevice and failing the login.
        //
        // LastAlertSentAt is written by the INSERT here, never by this UPDATE. The
        // alert belongs to the request that discovered the device; a loser that
        // reaches this UPDATE after the winner's insert sends nothing, so it must
        // stamp nothing. The one other writer is StampAlertAsync, for a platform
        // sign-in that sent no identifier (OI-305, rule 2), and it decides by its
        // own condition.
        //
        // This UPDATE, the one below it and the one of the alert name the person's index
        // (OI-114): on a small table the database would read every row by its key instead,
        // and wait for one that a forgetting holds after taking its entry (DeleteAsync).
        var updated = await connection.ExecuteAsync(@"
            UPDATE d
            SET [LastSeenAt] = @LastSeenAt,
                [DeviceName] = COALESCE(@DeviceName, d.[DeviceName])
            FROM [dbo].[UserKnownDevices] d WITH (INDEX ([UQ_UserKnownDevices_UserDevice]))
            WHERE d.[UserId] = @UserId AND d.[DeviceHash] = @DeviceHash",
            new
            {
                device.UserId,
                device.DeviceHash,
                device.DeviceName,
                device.LastSeenAt
            });

        if (updated > 0)
        {
            return false;
        }

        try
        {
            await connection.ExecuteAsync(@"
                INSERT INTO [dbo].[UserKnownDevices]
                    ([Id], [UserId], [DeviceHash], [DeviceName], [FirstSeenAt], [LastSeenAt], [LastAlertSentAt])
                VALUES
                    (@Id, @UserId, @DeviceHash, @DeviceName, @FirstSeenAt, @LastSeenAt, @LastAlertSentAt)",
                new
                {
                    device.Id,
                    device.UserId,
                    device.DeviceHash,
                    device.DeviceName,
                    device.FirstSeenAt,
                    device.LastSeenAt,
                    device.LastAlertSentAt
                });

            return true;
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627)
        {
            // A concurrent sign-in inserted first; fold this sighting into it
            // and report that this call did not discover the device.
            await connection.ExecuteAsync(@"
                UPDATE d
                SET [LastSeenAt] = @LastSeenAt
                FROM [dbo].[UserKnownDevices] d WITH (INDEX ([UQ_UserKnownDevices_UserDevice]))
                WHERE d.[UserId] = @UserId AND d.[DeviceHash] = @DeviceHash",
                new { device.UserId, device.DeviceHash, device.LastSeenAt });

            return false;
        }
    }

    /// <inheritdoc />
    public async Task<bool> StampAlertAsync(
        Guid userId,
        string deviceHash,
        DateTime alertedAt,
        DateTime floorStartsAt,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var parameters = new DynamicParameters();
        parameters.Add("UserId", userId);
        parameters.Add("DeviceHash", deviceHash);
        // DATETIME2, as the column is: the stamp is compared with later floors, and
        // Dapper's default DATETIME would round both values.
        parameters.Add("AlertedAt", alertedAt, DbType.DateTime2);
        parameters.Add("FloorStartsAt", floorStartsAt, DbType.DateTime2);

        // The condition is the decision. Two sign-ins of one signature that both read
        // the floor as clear reach this statement together; the row lock serialises
        // them, the second re-reads the row after the first commits, finds its stamp
        // inside the floor, and changes nothing. With the floor set to zero minutes
        // no stamp is inside it, and both write: the floor is off.
        var stamped = await connection.ExecuteAsync(@"
            UPDATE d
            SET [LastAlertSentAt] = @AlertedAt
            FROM [dbo].[UserKnownDevices] d WITH (INDEX ([UQ_UserKnownDevices_UserDevice]))
            WHERE d.[UserId] = @UserId AND d.[DeviceHash] = @DeviceHash
              AND (d.[LastAlertSentAt] IS NULL OR d.[LastAlertSentAt] <= @FloorStartsAt)",
            parameters);

        return stamped > 0;
    }

    private record UserKnownDeviceDto
    {
        public Guid Id { get; init; }
        public Guid UserId { get; init; }
        public string DeviceHash { get; init; } = string.Empty;
        public string? DeviceName { get; init; }
        public DateTime FirstSeenAt { get; init; }
        public DateTime LastSeenAt { get; init; }
        public DateTime? LastAlertSentAt { get; init; }

        public UserKnownDevice ToEntity() => new(
            Id, UserId, DeviceHash, DeviceName, FirstSeenAt, LastSeenAt, LastAlertSentAt);
    }
}
