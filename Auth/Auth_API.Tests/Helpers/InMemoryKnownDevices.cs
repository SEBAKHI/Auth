using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;

namespace Auth_API.Tests.Helpers;

/// <summary>
/// The UserKnownDevices table as the Dapper repository keeps it: one row per (user, signature);
/// the insert decides who discovered a device; a refresh writes LastSeenAt and the name, never
/// the stamp; the conditional stamp and the adoption carry their SQL conditions (OI-305, rules 2
/// and 3). Every read hands back a copy, as a database read does. The SQL text itself is pinned
/// by <c>UserKnownDeviceRuleSqlTests</c> and <c>UserKnownDeviceUpsertSqlTests</c>.
/// </summary>
internal sealed class InMemoryKnownDevices : IUserKnownDeviceRepository
{
    private readonly object _gate = new();
    private readonly Dictionary<(Guid, string), UserKnownDevice> _rows = [];
    private readonly List<string> _inserted = [];

    /// <summary>Every row, as stored now.</summary>
    public IReadOnlyCollection<UserKnownDevice> Rows
    {
        get { lock (_gate) { return _rows.Values.Select(Copy).ToList(); } }
    }

    /// <summary>The signature of every row this table inserted, in order: what the sign-ins wrote.</summary>
    public IReadOnlyList<string> InsertedSignatures
    {
        get { lock (_gate) { return _inserted.ToList(); } }
    }

    /// <summary>Puts a row in place as an earlier build or an earlier sign-in left it.</summary>
    public void Seed(UserKnownDevice row)
    {
        lock (_gate) { _rows[(row.UserId, row.DeviceHash)] = Copy(row); }
    }

    public Task<UserKnownDevice?> GetAsync(Guid userId, string deviceHash, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_rows.TryGetValue((userId, deviceHash), out var row) ? Copy(row) : null);
        }
    }

    public Task<DateTime?> GetLastAlertAtAsync(Guid userId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_rows.Values.Where(r => r.UserId == userId).Max(r => r.LastAlertSentAt));
        }
    }

    public Task<IReadOnlyList<UserKnownDevice>> GetForUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<UserKnownDevice>>(
                _rows.Values.Where(r => r.UserId == userId).Select(Copy).ToList());
        }
    }

    public Task<UserKnownDevice?> GetByIdAsync(Guid userId, Guid deviceId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var row = _rows.Values.SingleOrDefault(r => r.UserId == userId && r.Id == deviceId);
            return Task.FromResult(row is null ? null : Copy(row));
        }
    }

    public Task<bool> DeleteAsync(Guid userId, Guid deviceId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var row = _rows.Values.SingleOrDefault(r => r.UserId == userId && r.Id == deviceId);
            return Task.FromResult(row is not null && _rows.Remove((row.UserId, row.DeviceHash)));
        }
    }

    public Task<bool> AdoptLegacySignatureAsync(
        Guid userId, string legacyHash, string currentHash, DateTime firstSeenBefore, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            // The probe: a row under the older signature, first seen before the cutoff.
            if (!_rows.TryGetValue((userId, legacyHash), out var legacy) || !(legacy.FirstSeenAt < DateTime.MaxValue))
            {
                return Task.FromResult(false);
            }

            _rows.Remove((userId, legacyHash));
            if (!_rows.ContainsKey((userId, currentHash)))
            {
                // Renamed, so FirstSeenAt keeps saying when the browser was first seen.
                _rows[(userId, currentHash)] = new UserKnownDevice(
                    legacy.Id, userId, currentHash, legacy.DeviceName, legacy.FirstSeenAt, legacy.LastSeenAt,
                    legacy.LastAlertSentAt);
            }

            return Task.FromResult(true);
        }
    }

    public Task<bool> UpsertAsync(UserKnownDevice device, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var key = (device.UserId, device.DeviceHash);
            if (_rows.TryGetValue(key, out var existing))
            {
                // The UPDATE: LastSeenAt and the name. The stamp is the insert's, or the stamp's.
                _rows[key] = new UserKnownDevice(
                    existing.Id, existing.UserId, existing.DeviceHash, device.DeviceName ?? existing.DeviceName,
                    existing.FirstSeenAt, device.LastSeenAt, existing.LastAlertSentAt);
                return Task.FromResult(false);
            }

            _rows[key] = Copy(device);
            _inserted.Add(device.DeviceHash);
            return Task.FromResult(true);
        }
    }

    public Task<bool> StampAlertAsync(
        Guid userId, string deviceHash, DateTime alertedAt, DateTime floorStartsAt, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_rows.TryGetValue((userId, deviceHash), out var row)
                || (row.LastAlertSentAt is { } previous && previous > floorStartsAt))
            {
                return Task.FromResult(false);
            }

            _rows[(userId, deviceHash)] = new UserKnownDevice(
                row.Id, row.UserId, row.DeviceHash, row.DeviceName, row.FirstSeenAt, row.LastSeenAt, alertedAt);
            return Task.FromResult(true);
        }
    }

    private static UserKnownDevice Copy(UserKnownDevice row) => new(
        row.Id, row.UserId, row.DeviceHash, row.DeviceName, row.FirstSeenAt, row.LastSeenAt, row.LastAlertSentAt);
}
