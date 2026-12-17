using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Auth.Shared.Http;

/// <summary>
/// The API Gateway's proof of the client address it forwards (OI-332): an HMAC-SHA256, under the forwarding
/// key that only the gateway and the Auth API hold, over the <c>X-Forwarded-For</c> value the gateway sends.
/// The API takes a forwarded address only with a proof that verifies, so no other caller can choose the
/// address it is counted and recorded on: not a client of a deployment without a gateway, not a server that
/// holds the gateway token, not a neighbour on the same host.
/// </summary>
/// <remarks>
/// <para>
/// The key never travels: the header carries only the MAC, base64url, of <c>"oi-332:xff:"</c> followed by
/// the header value. A proof seen on the internal hop proves that one value and nothing else.
/// </para>
/// <para>
/// The key is the configured text as it is (<see cref="KeyConfigurationKey"/>), its UTF-8 bytes the MAC key:
/// the generators write 32 random bytes as base64, and both processes read the same file. A blank value is no
/// key: the gateway then sends no proof, and the API counts every request on its connection's address.
/// </para>
/// </remarks>
public sealed class ForwardedForProof
{
    /// <summary>The request header the gateway writes the proof in, after it sets <c>X-Forwarded-For</c>.</summary>
    public const string HeaderName = "X-Gateway-Forwarded-For-Proof";

    /// <summary>Where both processes read the key: the secrets file, or the PlainText development file.</summary>
    public const string KeyConfigurationKey = "Gateway:ForwardingKey";

    // Binds a MAC to this one use of the key.
    private const string Purpose = "oi-332:xff:";

    private static readonly int ProofLength = Base64Url.GetEncodedLength(HMACSHA256.HashSizeInBytes);

    private readonly byte[] _key;

    private ForwardedForProof(byte[] key) => _key = key;

    /// <summary>The proof under <paramref name="key"/>; null when no key is configured.</summary>
    public static ForwardedForProof? FromKey(string? key) =>
        string.IsNullOrWhiteSpace(key) ? null : new ForwardedForProof(Encoding.UTF8.GetBytes(key));

    /// <summary>The proof of <paramref name="forwardedFor"/>, the header value exactly as it is sent.</summary>
    public string Sign(string forwardedFor) => Base64Url.EncodeToString(Mac(forwardedFor));

    /// <summary>
    /// Whether <paramref name="proof"/> is this key's proof of <paramref name="forwardedFor"/>, compared in
    /// constant time. Anything that is not one base64url MAC is no proof.
    /// </summary>
    public bool Verifies(string forwardedFor, string? proof)
    {
        if (proof is null || proof.Length != ProofLength)
        {
            return false;
        }

        Span<byte> presented = stackalloc byte[HMACSHA256.HashSizeInBytes];
        return Base64Url.TryDecodeFromChars(proof, presented, out var written)
            && written == HMACSHA256.HashSizeInBytes
            && CryptographicOperations.FixedTimeEquals(Mac(forwardedFor), presented);
    }

    private byte[] Mac(string forwardedFor) =>
        HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(Purpose + forwardedFor));
}
