using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Primitives;

namespace Auth.Shared.Http;

/// <summary>
/// The one rule for a secret a request presents in a header (review of #234): the header arrives exactly once, its
/// value is not empty, and the SHA-256 digest of that value equals the expected digest, compared in fixed time, so
/// neither the value's length nor its first differing byte shows in the time the answer takes. The Auth API's gateway
/// token check and the API Gateway's edge proof both read a secret by it.
/// </summary>
public static class PresentedSecret
{
    /// <summary>The digest a value is compared by: SHA-256 over its UTF-8 bytes.</summary>
    public static byte[] DigestOf(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    /// <summary>Whether <paramref name="presented"/> is one non-empty value whose digest is <paramref name="expectedDigest"/>.</summary>
    public static bool Matches(StringValues presented, ReadOnlySpan<byte> expectedDigest) =>
        presented.Count == 1
        && !string.IsNullOrEmpty(presented[0])
        && CryptographicOperations.FixedTimeEquals(DigestOf(presented[0]!), expectedDigest);
}
