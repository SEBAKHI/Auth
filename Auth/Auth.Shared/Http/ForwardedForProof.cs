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
/// The wire format, for any other implementation or check: the <see cref="HeaderName"/> value is the
/// HMAC-SHA256 of the UTF-8 bytes of <c>"oi-332:xff:"</c> followed by the <see cref="CoveredHeaderName"/>
/// value exactly as sent, written as base64url without padding. The MAC key is the UTF-8 bytes of the key
/// text as configured (<see cref="KeyConfigurationKey"/>), not the bytes that text decodes to. The key never
/// travels, and a proof seen on the internal hop proves that one value and nothing else.
/// </para>
/// <para>
/// The generators write 32 random bytes as base64, and both processes read the same file. A blank value is no
/// key: the gateway then sends no proof, and the API counts every request on its connection's address. A key
/// that is not the base64 text of at least <see cref="MinimumKeyBytes"/> bytes stops either process at its
/// start (<see cref="FromKey"/>).
/// </para>
/// </remarks>
public sealed class ForwardedForProof
{
    /// <summary>The request header the gateway writes the proof in, after it sets <see cref="CoveredHeaderName"/>.</summary>
    public const string HeaderName = "X-Gateway-Forwarded-For-Proof";

    /// <summary>
    /// The header the proof covers: the client address the gateway observed. One name for both hosts, the
    /// gateway that sets and signs it and the Auth API's resolver, the one reader of it there.
    /// </summary>
    public const string CoveredHeaderName = "X-Forwarded-For";

    /// <summary>Where both processes read the key: the secrets file, or the PlainText development file.</summary>
    public const string KeyConfigurationKey = "Gateway:ForwardingKey";

    /// <summary>The fewest random bytes a key carries: what the generators write.</summary>
    public const int MinimumKeyBytes = 32;

    // Binds a MAC to this one use of the key.
    private const string Purpose = "oi-332:xff:";

    private static readonly int ProofLength = Base64Url.GetEncodedLength(HMACSHA256.HashSizeInBytes);

    private readonly byte[] _key;

    private ForwardedForProof(byte[] key) => _key = key;

    /// <summary>The proof under <paramref name="key"/>; null when no key is configured.</summary>
    /// <exception cref="InvalidOperationException">
    /// The key is set, and it is not the base64 text, in either alphabet, of at least
    /// <see cref="MinimumKeyBytes"/> bytes. A short key could be guessed offline from one value and its proof
    /// taken from the internal hop, and then any address signed. Both hosts read the key here at their start,
    /// so either one refuses to start on it.
    /// </exception>
    public static ForwardedForProof? FromKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        if (!IsBase64OfAtLeast(key, MinimumKeyBytes))
        {
            throw new InvalidOperationException(
                $"Refusing to start: {KeyConfigurationKey} is set, but it is not the base64 text of at least " +
                $"{MinimumKeyBytes} random bytes. Remove it where it is set: the Auth API then generates one at its " +
                "next start, and the API Gateway must read that same value.");
        }

        return new ForwardedForProof(Encoding.UTF8.GetBytes(key));
    }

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

    /// <summary>
    /// Base64 in the generators' alphabet or the URL-safe one, padded or not, decoding to at least
    /// <paramref name="bytes"/> bytes. No whitespace: the decoders skip it, while the MAC key is the text as it is.
    /// </summary>
    private static bool IsBase64OfAtLeast(string text, int bytes) =>
        !text.AsSpan().ContainsAny(" \t\r\n")
        && (Base64.IsValid(text, out var decoded) || Base64Url.IsValid(text, out decoded))
        && decoded >= bytes;
}
