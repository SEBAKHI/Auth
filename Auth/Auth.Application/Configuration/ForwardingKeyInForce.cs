using System.Security.Cryptography;
using System.Text;

namespace Auth.Application.Configuration;

/// <summary>
/// The forwarding key this process runs with, kept as its fingerprint alone (OI-332 PR 2, R2-17): read once at
/// startup, as the client address resolver reads the key. The Secret keys page compares it with the key in the
/// secrets file to say whether this API still has to restart after a rotation.
/// </summary>
/// <param name="Fingerprint">The key's fingerprint (<see cref="FingerprintOf"/>), or null when none is configured.</param>
public sealed record ForwardingKeyInForce(string? Fingerprint)
{
    /// <summary>
    /// A one-way fingerprint of a forwarding key's text: SHA-256 over a label of its own and the key. Two keys
    /// have the same fingerprint when they are the same key, and a fingerprint tells nothing of the key.
    /// </summary>
    public static string? FingerprintOf(string? key) =>
        string.IsNullOrWhiteSpace(key)
            ? null
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("oi-332:forwarding-key-fingerprint:" + key.Trim())));
}
