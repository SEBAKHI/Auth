using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Primitives;

namespace Auth.Shared.Http;

/// <summary>
/// The proof that a request reaching the API Gateway came through this deployment's own proxy or CDN (OI-332 PR 2,
/// decided 2026-12-19, R2-23): the header <see cref="HeaderName"/>, whose value is the gateway secret
/// <see cref="SecretConfigurationKey"/>. A CDN's address ranges are shared by all its customers, so a connection
/// from them proves nothing on its own: this deployment's CDN account adds the header to every request it sends,
/// and the gateway believes the client a known network names only when the header is there once, holding the
/// secret.
/// </summary>
/// <remarks>
/// The secret is generated in the console and kept in the secrets file; it never travels anywhere else. The
/// gateway compares SHA-256 digests in constant time, as the Auth API compares the gateway token, and removes the
/// header from everything it forwards.
/// </remarks>
public sealed class EdgeProof
{
    /// <summary>The header the proxy adds, with the secret as its value.</summary>
    public const string HeaderName = "X-Edge-Proof";

    /// <summary>Where the gateway reads the secret: the secrets file, or the PlainText development file.</summary>
    public const string SecretConfigurationKey = "Gateway:EdgeSecret";

    /// <summary>The fewest characters a secret holds; the console's generator writes 43.</summary>
    public const int MinimumSecretLength = 32;

    private readonly byte[] _digest;

    private EdgeProof(byte[] digest) => _digest = digest;

    /// <summary>The proof over <paramref name="secret"/>; null when none is configured.</summary>
    /// <exception cref="InvalidOperationException">
    /// The secret is shorter than <see cref="MinimumSecretLength"/> characters: a short value could be guessed from
    /// the shared ranges one request at a time.
    /// </exception>
    public static EdgeProof? FromSecret(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            return null;
        }

        var value = secret.Trim();
        if (value.Length < MinimumSecretLength)
        {
            throw new InvalidOperationException(
                $"Refusing to start: {SecretConfigurationKey} holds fewer than {MinimumSecretLength} characters, which " +
                "could be guessed. Generate it in the console (Secret keys, GatewayEdgeSecret).");
        }

        return new EdgeProof(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }

    /// <summary>Whether <paramref name="presented"/> is the header once, holding the secret.</summary>
    public bool IsCarriedBy(StringValues presented) =>
        presented.Count == 1
        && presented[0] is { } value
        && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(value)), _digest);
}
