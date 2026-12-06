using System.Formats.Asn1;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using Auth.Infrastructure.Security;
using Auth.Sdk;
using Auth.Sdk.TokenManagement;

namespace Auth_API.Tests.Sdk;

/// <summary>
/// The SDK's machine-key reader (OI-307): it reads PKCS#8 and SEC1 P-256 keys without the PEM and
/// PKCS#8 imports that need the Windows user profile, and refuses everything else.
/// </summary>
public sealed class P256PrivateKeyPemTests
{
    private const string EcPublicKeyOid = "1.2.840.10045.2.1";
    private const string P256Oid = "1.2.840.10045.3.1.7";
    private const string P384Oid = "1.3.132.0.34";
    private const string Secp256k1Oid = "1.3.132.0.10";

    /// <summary>The DER of the P-256 named-curve OID, as openssl writes it in an EC PARAMETERS block.</summary>
    private const string OpensslParametersBlock = "-----BEGIN EC PARAMETERS-----\nBggqhkjOPQMBBw==\n-----END EC PARAMETERS-----\n";

    private static readonly byte[] Data = Encoding.UTF8.GetBytes("machine assertion signing input");

    // --- T1: no profile-bound import anywhere in the SDK ---

    [Fact]
    public void TheSdkAssembly_ReferencesNoProfileBoundKeyImport()
    {
        using var stream = File.OpenRead(typeof(AuthSystemOptions).Assembly.Location);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();

        var referenced = metadata.MemberReferences
            .Select(handle => metadata.GetMemberReference(handle))
            .Where(member => member.GetKind() == MemberReferenceKind.Method)
            .Select(member => metadata.GetString(member.Name))
            .ToList();

        // The scan sees the SDK's calls: it has methods to look at, and it finds the import the reader does use.
        referenced.Should().NotBeEmpty();
        referenced.Should().Contain(nameof(ECAlgorithm.ImportParameters));
        // An allow-list: ImportFromPem, the PKCS#8 imports, ImportECPrivateKey and CngKey.Import all start
        // with "Import", and every one of them but ImportParameters can reach the profile-bound import.
        referenced.Where(name => name.StartsWith("Import", StringComparison.Ordinal)).Distinct()
            .Should().Equal(nameof(ECAlgorithm.ImportParameters));
    }

    // --- T2: the console's own keys, as PKCS#8 and as SEC1 ---

    [Fact]
    public void Read_FiftyConsoleKeys_AsPkcs8AndAsSec1_SignForTheOriginalPublicKey()
    {
        var material = new MachineKeyMaterial();
        for (var i = 0; i < 50; i++)
        {
            var issued = material.Generate().PrivateKeyPem;
            issued.Should().StartWith("-----BEGIN PRIVATE KEY-----");
            using var original = ECDsa.Create();
            original.ImportFromPem(issued); // the test's own reference copy; the SDK never calls this

            AssertSameKey(original, issued);
            AssertSameKey(original, original.ExportECPrivateKeyPem());
        }
    }

    [Fact]
    public void Read_APrivateKeyWithoutItsLeadingZeroByte_IsPaddedToTheFieldSize()
    {
        // .NET writes D at the field size; another encoder may drop its leading zero bytes, as DER
        // does for an INTEGER. A key whose D starts with 0x00 is drawn until one appears.
        using var original = KeyWhoseScalarStartsWithZero();
        var parameters = original.ExportParameters(includePrivateParameters: true);
        ReadPrivateKeyOctets(original.ExportECPrivateKey()).Should().HaveCount(32, ".NET's own SEC1 export keeps the leading zero");

        var stripped = parameters.D!.SkipWhile(b => b == 0).ToArray();
        stripped.Length.Should().BeLessThan(32);

        var sec1 = Sec1(stripped, P256Oid, Uncompressed(parameters.Q));
        AssertSameKey(original, Pem("EC PRIVATE KEY", sec1));
        AssertSameKey(original, Pem("PRIVATE KEY", Pkcs8(P256Oid, sec1)));
    }

    // --- T3: the other accepted layouts ---

    [Fact]
    public void Read_APkcs8KeyWithoutItsPublicPoint_DerivesThePublicKey()
    {
        using var original = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var d = original.ExportParameters(includePrivateParameters: true).D!;

        AssertSameKey(original, Pem("PRIVATE KEY", Pkcs8(P256Oid, Sec1(d, curve: null, point: null))));
    }

    [Fact]
    public void Read_TheOpensslLayout_SkipsTheEcParametersBlock()
    {
        using var original = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        AssertSameKey(original, OpensslParametersBlock + original.ExportECPrivateKeyPem());
    }

    [Fact]
    public void Read_ABerEncodedKey_IsAccepted()
    {
        // The outer SEQUENCEs re-encoded with BER's indefinite length (30 80 … 00 00): valid BER, not DER.
        using var original = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        AssertSameKey(original, Pem("PRIVATE KEY", IndefiniteLength(original.ExportPkcs8PrivateKey())));
        AssertSameKey(original, Pem("EC PRIVATE KEY", IndefiniteLength(original.ExportECPrivateKey())));
    }

    // --- T4: refusals ---

    [Fact]
    public void Read_AP384Key_IsRefusedAsAnotherCurve()
    {
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);

        FluentActions.Invoking(() => P256PrivateKeyPem.Read(p384.ExportPkcs8PrivateKeyPem())).Should().Throw<NotSupportedException>();
        FluentActions.Invoking(() => P256PrivateKeyPem.Read(p384.ExportECPrivateKeyPem())).Should().Throw<NotSupportedException>();
    }

    [Fact]
    public void Read_A256BitKeyOnAnotherCurve_WithoutItsPublicPoint_IsRefusedAsAnotherCurve()
    {
        // secp256k1: its 32-byte scalar passes the length check, so only the curve check refuses it.
        var d = RandomNumberGenerator.GetBytes(32);
        d[0] = 0x01;

        FluentActions.Invoking(() => P256PrivateKeyPem.Read(Pem("EC PRIVATE KEY", Sec1(d, Secp256k1Oid, point: null))))
            .Should().Throw<NotSupportedException>();
        FluentActions.Invoking(() => P256PrivateKeyPem.Read(Pem("PRIVATE KEY", Pkcs8(Secp256k1Oid, Sec1(d, curve: null, point: null)))))
            .Should().Throw<NotSupportedException>();
    }

    public static TheoryData<string> Unreadable => new()
    {
        "rsa", "public-only", "encrypted", "no-pem", "malformed-der", "sec1-without-curve",
        "two-curves", "sec1-version-2", "scalar-too-long", "pkcs8-version-2", "two-keys", "encrypted-then-plain",
    };

    [Theory]
    [MemberData(nameof(Unreadable))]
    public void Read_ATextThatIsNotAP256PrivateKey_IsRefusedAsUnreadable(string kind)
    {
        var thrown = FluentActions.Invoking(() => P256PrivateKeyPem.Read(UnreadablePem(kind))).Should().Throw<Exception>().Which;

        thrown.Should().Match<Exception>(e => e is InvalidDataException || e is AsnContentException || e is CryptographicException);
    }

    /// <summary>Texts the reader must refuse as not a readable P-256 private key, by name.</summary>
    internal static string UnreadablePem(string kind)
    {
        using var p256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var d = p256.ExportParameters(includePrivateParameters: true).D!;
        switch (kind)
        {
            case "rsa":
                using (var rsa = RSA.Create(2048))
                {
                    return rsa.ExportPkcs8PrivateKeyPem();
                }

            case "public-only":
                return p256.ExportSubjectPublicKeyInfoPem();
            case "encrypted":
                return p256.ExportEncryptedPkcs8PrivateKeyPem(
                    "not-a-real-passphrase", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000));
            case "no-pem":
                return "this is not a key";
            case "malformed-der":
                return "-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----\n";
            case "sec1-without-curve":
                return Pem("EC PRIVATE KEY", Sec1(d, curve: null, point: null));
            case "two-curves":
                return Pem("PRIVATE KEY", Pkcs8(P256Oid, Sec1(d, P384Oid, point: null)));
            case "sec1-version-2":
                return Pem("EC PRIVATE KEY", Sec1(d, P256Oid, point: null, version: 2));
            case "scalar-too-long":
                return Pem("EC PRIVATE KEY", Sec1([1, .. d], P256Oid, point: null));
            case "two-keys":
                using (var other = ECDsa.Create(ECCurve.NamedCurves.nistP256))
                {
                    return p256.ExportPkcs8PrivateKeyPem() + "\n" + other.ExportPkcs8PrivateKeyPem();
                }

            case "encrypted-then-plain":
                return UnreadablePem("encrypted") + "\n" + p256.ExportPkcs8PrivateKeyPem();
            case "pkcs8-version-2":
                return Pem("PRIVATE KEY", Pkcs8(P256Oid, Sec1(d, curve: null, point: null), version: 2));
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    // --- helpers ---

    /// <summary>The key read from <paramref name="pem"/> is <paramref name="original"/>: same public key, and it signs for it.</summary>
    private static void AssertSameKey(ECDsa original, string pem)
    {
        using var loaded = P256PrivateKeyPem.Read(pem);

        loaded.KeySize.Should().Be(256);
        loaded.ExportSubjectPublicKeyInfo().Should().Equal(original.ExportSubjectPublicKeyInfo());
        original.VerifyData(Data, loaded.SignData(Data, HashAlgorithmName.SHA256), HashAlgorithmName.SHA256).Should().BeTrue();
    }

    private static ECDsa KeyWhoseScalarStartsWithZero()
    {
        for (var attempt = 0; attempt < 100_000; attempt++)
        {
            var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            if (key.ExportParameters(includePrivateParameters: true).D![0] == 0)
            {
                return key;
            }

            key.Dispose();
        }

        throw new InvalidOperationException("No P-256 key with a leading zero byte in 100000 draws.");
    }

    private static byte[] ReadPrivateKeyOctets(byte[] sec1)
    {
        var key = new AsnReader(sec1, AsnEncodingRules.DER).ReadSequence();
        key.ReadInteger();
        return key.ReadOctetString();
    }

    private static byte[] Uncompressed(ECPoint q) => [0x04, .. q.X!, .. q.Y!];

    /// <summary>The same outer SEQUENCE with BER's indefinite length instead of DER's definite one.</summary>
    private static byte[] IndefiniteLength(byte[] der)
    {
        der[0].Should().Be(0x30);
        var header = der[1] < 0x80 ? 2 : 2 + (der[1] & 0x7F);
        return [0x30, 0x80, .. der[header..], 0x00, 0x00];
    }

    private static byte[] Sec1(byte[] d, string? curve, byte[]? point, int version = 1)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(version);
            writer.WriteOctetString(d);
            if (curve is not null)
            {
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
                {
                    writer.WriteObjectIdentifier(curve);
                }
            }

            if (point is not null)
            {
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true)))
                {
                    writer.WriteBitString(point);
                }
            }
        }

        return writer.Encode();
    }

    private static byte[] Pkcs8(string curve, byte[] sec1, int version = 0)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(version);
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(EcPublicKeyOid);
                writer.WriteObjectIdentifier(curve);
            }

            writer.WriteOctetString(sec1);
        }

        return writer.Encode();
    }

    private static string Pem(string label, byte[] der) => new(PemEncoding.Write(label, der));
}
