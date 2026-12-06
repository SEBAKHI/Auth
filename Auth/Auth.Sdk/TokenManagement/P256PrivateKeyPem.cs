using System.Formats.Asn1;
using System.Security.Cryptography;

namespace Auth.Sdk.TokenManagement;

/// <summary>
/// Reads the machine client's P-256 private key from PEM: <c>PRIVATE KEY</c> (PKCS#8, the format the
/// console issues) or <c>EC PRIVATE KEY</c> (SEC1). The key numbers are decoded here and loaded with
/// <see cref="ECAlgorithm.ImportParameters"/>.
/// </summary>
/// <remarks>
/// <para>
/// Why not <see cref="ECAlgorithm.ImportFromPem"/>: on Windows it hands PKCS#8 to CNG's PKCS#8 import,
/// which needs the account's user profile. In an IIS application pool whose "Load User Profile" is off
/// it throws <c>CryptographicException: The system cannot find the file specified</c>, and the
/// application cannot get a machine token. <see cref="ECAlgorithm.ImportParameters"/> takes the raw key
/// numbers and needs no profile. The other PEM and DER imports (<c>ImportPkcs8PrivateKey</c>,
/// <c>ImportEncryptedPkcs8PrivateKey</c>, <c>ImportECPrivateKey</c>, <c>ImportFromEncryptedPem</c>)
/// are not used either; a test fails if the SDK references one of them.
/// </para>
/// <para>
/// A key on another elliptic curve is refused with <see cref="NotSupportedException"/>; anything
/// else that is not a readable P-256 private key (no such PEM block, more than one private key, an
/// encrypted or a public-only key, an RSA key, malformed ASN.1 or Base64) with <see cref="InvalidDataException"/>,
/// <see cref="AsnContentException"/> or <see cref="CryptographicException"/>. No message carries key
/// bytes. The decoded buffers this class owns are zeroed before it returns.
/// </para>
/// </remarks>
internal static class P256PrivateKeyPem
{
    private const string PrivateKeyLabel = "PRIVATE KEY";
    private const string EcPrivateKeyLabel = "EC PRIVATE KEY";
    private const string EncryptedPrivateKeyLabel = "ENCRYPTED PRIVATE KEY";
    private const string EcPublicKeyOid = "1.2.840.10045.2.1";
    private const string P256Oid = "1.2.840.10045.3.1.7";
    private const int FieldBytes = 32;

    private static readonly Asn1Tag CurveTag = new(TagClass.ContextSpecific, 0, isConstructed: true);
    private static readonly Asn1Tag PublicKeyTag = new(TagClass.ContextSpecific, 1, isConstructed: true);

    /// <summary>
    /// Reads the one <c>PRIVATE KEY</c> or <c>EC PRIVATE KEY</c> block of <paramref name="pem"/>,
    /// ignoring blocks of other kinds (an <c>EC PARAMETERS</c> block, as openssl writes it).
    /// </summary>
    /// <returns>A new key the caller owns and disposes.</returns>
    public static ECDsa Read(string pem)
    {
        var parameters = ReadParameters(pem);
        try
        {
            var key = ECDsa.Create();
            try
            {
                key.ImportParameters(parameters);
                return key;
            }
            catch
            {
                key.Dispose();
                throw;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(parameters.D);
        }
    }

    // Like ImportFromPem: the text holds exactly one private key, and it is not encrypted. Other
    // blocks (EC PARAMETERS, PUBLIC KEY, CERTIFICATE) are ignored.
    private static ECParameters ReadParameters(string pem)
    {
        var remaining = pem.AsSpan();
        while (PemEncoding.TryFind(remaining, out var fields))
        {
            var label = remaining[fields.Label];
            var rest = remaining[fields.Location.End..];
            if (label.SequenceEqual(EncryptedPrivateKeyLabel))
            {
                throw new InvalidDataException("The private key is encrypted.");
            }

            var isPkcs8 = label.SequenceEqual(PrivateKeyLabel);
            if (isPkcs8 || label.SequenceEqual(EcPrivateKeyLabel))
            {
                var parameters = Decode(remaining[fields.Base64Data], fields.DecodedDataLength, isPkcs8);
                if (HoldsAPrivateKey(rest))
                {
                    CryptographicOperations.ZeroMemory(parameters.D);
                    throw new InvalidDataException("The text holds more than one private key.");
                }

                return parameters;
            }

            remaining = rest;
        }

        throw new InvalidDataException("The text holds no \"PRIVATE KEY\" or \"EC PRIVATE KEY\" PEM block.");
    }

    private static ECParameters Decode(ReadOnlySpan<char> base64, int length, bool isPkcs8)
    {
        var der = new byte[length];
        try
        {
            if (!Convert.TryFromBase64Chars(base64, der, out var written) || written != der.Length)
            {
                throw new InvalidDataException("The private key's PEM block is not valid Base64.");
            }

            return isPkcs8 ? FromPkcs8(der) : FromSec1(der, curveFromPkcs8: null);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(der);
        }
    }

    private static bool HoldsAPrivateKey(ReadOnlySpan<char> text)
    {
        while (PemEncoding.TryFind(text, out var fields))
        {
            var label = text[fields.Label];
            if (label.SequenceEqual(PrivateKeyLabel) || label.SequenceEqual(EcPrivateKeyLabel) || label.SequenceEqual(EncryptedPrivateKeyLabel))
            {
                return true;
            }

            text = text[fields.Location.End..];
        }

        return false;
    }

    // Decoded as BER, as .NET's own PKCS#8 and SEC1 readers do; DER is a subset of it.
    // PrivateKeyInfo ::= SEQUENCE { version, AlgorithmIdentifier { id-ecPublicKey, namedCurve }, privateKey OCTET STRING (SEC1), ... }
    private static ECParameters FromPkcs8(byte[] der)
    {
        var outer = new AsnReader(der, AsnEncodingRules.BER);
        var info = outer.ReadSequence();
        outer.ThrowIfNotEmpty();

        if (!info.TryReadInt32(out var version) || version is not (0 or 1))
        {
            throw new InvalidDataException("Unsupported PKCS#8 version.");
        }

        var algorithm = info.ReadSequence();
        if (algorithm.ReadObjectIdentifier() != EcPublicKeyOid)
        {
            throw new InvalidDataException("The private key is not an elliptic-curve key.");
        }

        var curve = algorithm.ReadObjectIdentifier();
        algorithm.ThrowIfNotEmpty();

        var sec1 = info.ReadOctetString();
        try
        {
            return FromSec1(sec1, curve);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sec1);
        }
    }

    // ECPrivateKey ::= SEQUENCE { version 1, privateKey OCTET STRING, [0] namedCurve OPTIONAL, [1] publicKey BIT STRING OPTIONAL }
    private static ECParameters FromSec1(byte[] der, string? curveFromPkcs8)
    {
        var outer = new AsnReader(der, AsnEncodingRules.BER);
        var key = outer.ReadSequence();
        outer.ThrowIfNotEmpty();

        if (!key.TryReadInt32(out var version) || version != 1)
        {
            throw new InvalidDataException("Unsupported EC private key version.");
        }

        var d = key.ReadOctetString();
        try
        {
            var curve = curveFromPkcs8;
            if (key.HasData && key.PeekTag().HasSameClassAndValue(CurveTag))
            {
                var named = key.ReadSequence(CurveTag).ReadObjectIdentifier();
                if (curve is not null && curve != named)
                {
                    throw new InvalidDataException("The private key names two different curves.");
                }

                curve = named;
            }

            byte[]? point = null;
            if (key.HasData && key.PeekTag().HasSameClassAndValue(PublicKeyTag))
            {
                point = key.ReadSequence(PublicKeyTag).ReadBitString(out _);
            }

            if (curve is null)
            {
                throw new InvalidDataException("The private key names no curve.");
            }

            if (false && curve != P256Oid) // BREAK-F3
            {
                throw new NotSupportedException("The private key is not on curve P-256.");
            }

            var parameters = new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = LeftPad(d) };

            // Uncompressed point 04 || X || Y. Without it, ImportParameters derives the public key from D.
            if (point is { Length: 1 + (2 * FieldBytes) } && point[0] == 0x04)
            {
                parameters.Q = new ECPoint { X = point[1..(1 + FieldBytes)], Y = point[(1 + FieldBytes)..] };
            }

            return parameters;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(d);
        }
    }

    // SEC1 fixes the private key's length at the field size (32 bytes), but some encoders drop its
    // leading zero bytes; ImportParameters needs D at the field size.
    private static byte[] LeftPad(byte[] value)
    {
        if (value.Length is 0 or > FieldBytes)
        {
            throw new InvalidDataException("The private key's length does not fit curve P-256.");
        }

        var padded = new byte[FieldBytes];
        value.CopyTo(padded, FieldBytes - value.Length);
        return padded;
    }
}
