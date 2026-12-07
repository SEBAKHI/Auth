using System.Security.Cryptography;
using System.Text;
using Auth.Domain.Primitives;

namespace Auth.Domain.Entities;

/// <summary>
/// A device a user has signed in from before.
///
/// Recognition only. The signature is client-influenced and therefore
/// spoofable, so it must never be read as an authorization input — its single
/// job is to decide whether a sign-in is worth telling the user about. An
/// attacker able to forge it already has the victim's browser storage.
/// </summary>
public class UserKnownDevice : EntityBase
{
    /// <summary>Gets the owning user.</summary>
    public Guid UserId { get; private set; }

    /// <summary>Gets the SHA-256 signature that identifies the device.</summary>
    public string DeviceHash { get; private set; } = string.Empty;

    /// <summary>Gets the human label for the alert, e.g. "Chrome on Windows".</summary>
    public string? DeviceName { get; private set; }

    /// <summary>Gets when this device was first seen.</summary>
    public DateTime FirstSeenAt { get; private set; }

    /// <summary>Gets when this device was last seen.</summary>
    public DateTime LastSeenAt { get; private set; }

    /// <summary>
    /// Gets when the new-device email was last arranged for this device, if it was. Written
    /// by the row's insert, when its first sighting is due a notice, or by the stamp of a
    /// platform sign-in that sent no identifier: such a sign-in is a new device every time
    /// (OI-305, rule 2), so its row is stamped again at each notice. The per-person floor
    /// reads the latest of these across the account's devices.
    /// </summary>
    public DateTime? LastAlertSentAt { get; private set; }

    /// <summary>
    /// The instant the client began sending its device identifier on every request, in the
    /// code (the <c>X-Device-Id</c> header). Only a row first seen before it may be adopted
    /// by an identifier: such a row was written by a sign-in path that did not send one yet,
    /// for a browser that now names itself. A row first seen after it was written by a
    /// request that sent none: a client without browser storage, or anyone holding the
    /// password who leaves the header out. Letting an identifier inherit such a row would let
    /// anyone inherit its silence (OI-305, rule 3).
    /// </summary>
    /// <remarks>
    /// A date of the code, not of a deployment. A deployment that installed the header later
    /// keeps the rows written between the two dates out of adoption, and each of them costs
    /// at most one new-device email at its browser's next sign-in: the safe direction.
    /// </remarks>
    public static readonly DateTime IdentifierHeaderShippedAtUtc =
        new(2026, 8, 11, 0, 0, 0, DateTimeKind.Utc);

    private UserKnownDevice()
    {
    }

    public UserKnownDevice(
        Guid id,
        Guid userId,
        string deviceHash,
        string? deviceName,
        DateTime firstSeenAt,
        DateTime lastSeenAt,
        DateTime? lastAlertSentAt) : base(id)
    {
        UserId = userId;
        DeviceHash = deviceHash;
        DeviceName = deviceName;
        FirstSeenAt = firstSeenAt;
        LastSeenAt = lastSeenAt;
        LastAlertSentAt = lastAlertSentAt;
    }

    /// <summary>Creates a first sighting of a device.</summary>
    public static UserKnownDevice Create(
        Guid userId,
        string deviceHash,
        string? deviceName,
        DateTime? alertSentAt = null)
    {
        var now = DateTime.UtcNow;
        return new UserKnownDevice(Guid.NewGuid(), userId, deviceHash, deviceName, now, now, alertSentAt);
    }

    /// <summary>
    /// Derives the signature for a device.
    ///
    /// Browser and OS *families* only — versions are excluded because browsers
    /// update themselves, and an alert on every update trains the user to
    /// ignore the alert. The client-supplied device id is what makes two
    /// machines running the same browser distinguishable; without it the
    /// signature is the browser family and system alone, which anyone can
    /// match by sending that user agent. So it identifies nothing: a platform
    /// sign-in without an id is a new device every time (OI-305, rule 2).
    /// </summary>
    public static string ComputeHash(string? deviceId, string? browser, string? os)
    {
        var material = string.Join(
            '|',
            deviceId?.Trim() ?? string.Empty,
            browser ?? string.Empty,
            os ?? string.Empty);

        return Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }

    /// <summary>Records another sign-in from this device.</summary>
    public void Touch(string? deviceName)
    {
        LastSeenAt = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(deviceName))
        {
            DeviceName = deviceName;
        }
    }
}
