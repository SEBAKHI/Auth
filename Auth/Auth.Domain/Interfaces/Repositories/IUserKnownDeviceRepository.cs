using Auth.Domain.Entities;

namespace Auth.Domain.Interfaces.Repositories;

/// <summary>
/// Repository for the devices a user has signed in from before.
/// </summary>
public interface IUserKnownDeviceRepository
{
    /// <summary>Finds one device by its signature, or null when unrecognised.</summary>
    Task<UserKnownDevice?> GetAsync(Guid userId, string deviceHash, CancellationToken cancellationToken);

    /// <summary>
    /// When this user was last told about a new device, across all of their
    /// devices. Backs the per-user alert floor: someone who clears site data
    /// every session presents a new signature every time, and without a floor
    /// that is one email per sign-in forever.
    /// </summary>
    Task<DateTime?> GetLastAlertAtAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Every browser this user has signed in from, most recently seen first.
    /// </summary>
    Task<IReadOnlyList<UserKnownDevice>> GetForUserAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Finds one of the user's devices by its row id. Scoped to the user on
    /// purpose: an id belonging to someone else must read as absent, not as
    /// forbidden, so the endpoint cannot be used to test whether an id exists.
    /// </summary>
    Task<UserKnownDevice?> GetByIdAsync(Guid userId, Guid deviceId, CancellationToken cancellationToken);

    /// <summary>
    /// Removes one of the user's devices. Returns false when nothing matched,
    /// which covers both a bad id and a concurrent delete.
    /// </summary>
    Task<bool> DeleteAsync(Guid userId, Guid deviceId, CancellationToken cancellationToken);

    /// <summary>
    /// Moves a browser recorded under an older signature onto its current one.
    ///
    /// The signature covers the client's device id, and that id was not sent on
    /// every path that creates a session — so an account can hold a row hashed
    /// from an empty id for a browser that now identifies itself properly.
    /// Without this the browser would be recorded twice: once under each
    /// signature, with a "new device" email announcing the second.
    ///
    /// Also repoints that browser's sessions, so adopting the row does not
    /// detach the sessions already filed under it. When the current signature is
    /// already present the older row is removed instead of renamed, which is
    /// what makes calling this twice harmless.
    ///
    /// Only an older row first seen before <paramref name="firstSeenBefore"/> is
    /// adopted (OI-305, rule 3): the decision and both writes carry the condition,
    /// inside one transaction, so they cannot disagree.
    /// </summary>
    /// <param name="firstSeenBefore">
    /// The adoption cutoff, <see cref="UserKnownDevice.IdentifierHeaderShippedAtUtc"/>.
    /// </param>
    /// <returns>True when an older row was found and adopted.</returns>
    Task<bool> AdoptLegacySignatureAsync(
        Guid userId,
        string legacyHash,
        string currentHash,
        DateTime firstSeenBefore,
        CancellationToken cancellationToken);

    /// <summary>
    /// Records a sighting, inserting the device or refreshing an existing row.
    /// Returns true only when a row was inserted — concurrent sign-ins from the
    /// same new device race here, and this is what decides which one is the
    /// discovery and which is a duplicate. <see cref="UserKnownDevice.LastAlertSentAt"/>
    /// is written only by the insert: refreshing a row never stamps an alert.
    /// </summary>
    Task<bool> UpsertAsync(UserKnownDevice device, CancellationToken cancellationToken);

    /// <summary>
    /// Stamps <see cref="UserKnownDevice.LastAlertSentAt"/> on an existing row, unless the
    /// row's own stamp is later than <paramref name="floorStartsAt"/>. Returns true only
    /// when this call wrote the stamp: two concurrent sign-ins of one signature both
    /// reach here, the database serialises them on the row, and the second meets the
    /// first one's stamp and writes nothing. That answer, not the earlier read of the
    /// floor, decides which of them sends the notice. With the floor set to zero minutes
    /// no stamp is inside it, so both write: the floor is off.
    /// </summary>
    /// <param name="alertedAt">The sign-in's instant, written as the stamp.</param>
    /// <param name="floorStartsAt">
    /// <paramref name="alertedAt"/> less the per-person floor: a stamp at or before it is
    /// outside the floor.
    /// </param>
    Task<bool> StampAlertAsync(
        Guid userId,
        string deviceHash,
        DateTime alertedAt,
        DateTime floorStartsAt,
        CancellationToken cancellationToken);
}
