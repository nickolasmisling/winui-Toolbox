using System;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Toolbox.Extension.CryptoQrStudio.Core;

public enum KeyAlgorithm
{
    Rsa2048,
    Rsa3072,
    Rsa4096,
    EcdsaP256,
    EcdsaP384,
    EcdsaP521
}

public sealed record GeneratedKeyBundle(
    KeyAlgorithm Algorithm,
    string SubjectName,
    string PublicKeyPem,
    string PrivateKeyPem,
    string CsrPem,
    string CertificatePem,
    string PublicKeyFingerprintSha256);

/// <summary>
/// Pure-.NET 8 BCL asymmetric keypair, PKCS#8 PEM, PKCS#10 CSR, and X.509 self-signed certificate generator.
/// </summary>
public static class AsymmetricKeyService
{
    public static GeneratedKeyBundle GenerateBundle(
        KeyAlgorithm algorithm,
        string commonName = "localhost",
        int validityDays = 365)
    {
        string cn = string.IsNullOrWhiteSpace(commonName) ? "localhost" : commonName.Trim();
        var subject = new X500DistinguishedName($"CN={cn}");
        DateTimeOffset now = DateTimeOffset.UtcNow;

        return algorithm switch
        {
            KeyAlgorithm.Rsa2048 => GenerateRsaBundle(algorithm, 2048, subject, cn, now, validityDays),
            KeyAlgorithm.Rsa3072 => GenerateRsaBundle(algorithm, 3072, subject, cn, now, validityDays),
            KeyAlgorithm.Rsa4096 => GenerateRsaBundle(algorithm, 4096, subject, cn, now, validityDays),
            KeyAlgorithm.EcdsaP256 => GenerateEcdsaBundle(algorithm, ECCurve.NamedCurves.nistP256, HashAlgorithmName.SHA256, subject, cn, now, validityDays),
            KeyAlgorithm.EcdsaP384 => GenerateEcdsaBundle(algorithm, ECCurve.NamedCurves.nistP384, HashAlgorithmName.SHA384, subject, cn, now, validityDays),
            KeyAlgorithm.EcdsaP521 => GenerateEcdsaBundle(algorithm, ECCurve.NamedCurves.nistP521, HashAlgorithmName.SHA512, subject, cn, now, validityDays),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm))
        };
    }

    private static GeneratedKeyBundle GenerateRsaBundle(
        KeyAlgorithm alg,
        int keySizeBits,
        X500DistinguishedName subject,
        string cn,
        DateTimeOffset now,
        int validityDays)
    {
        using var rsa = RSA.Create(keySizeBits);
        string pubPem = rsa.ExportSubjectPublicKeyInfoPem();
        string privPem = rsa.ExportPkcs8PrivateKeyPem();
        string fingerprint = Convert.ToHexString(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo()));

        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        AddDevExtensions(req, cn);
        string csrPem = req.CreateSigningRequestPem();

        using X509Certificate2 cert = req.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(Math.Max(1, validityDays)));
        string certPem = cert.ExportCertificatePem();

        return new GeneratedKeyBundle(alg, cn, pubPem, privPem, csrPem, certPem, fingerprint);
    }

    private static GeneratedKeyBundle GenerateEcdsaBundle(
        KeyAlgorithm alg,
        ECCurve curve,
        HashAlgorithmName hashAlg,
        X500DistinguishedName subject,
        string cn,
        DateTimeOffset now,
        int validityDays)
    {
        using var ecdsa = ECDsa.Create(curve);
        string pubPem = ecdsa.ExportSubjectPublicKeyInfoPem();
        string privPem = ecdsa.ExportPkcs8PrivateKeyPem();
        string fingerprint = Convert.ToHexString(SHA256.HashData(ecdsa.ExportSubjectPublicKeyInfo()));

        var req = new CertificateRequest(subject, ecdsa, hashAlg);
        AddDevExtensions(req, cn);
        string csrPem = req.CreateSigningRequestPem();

        using X509Certificate2 cert = req.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(Math.Max(1, validityDays)));
        string certPem = cert.ExportCertificatePem();

        return new GeneratedKeyBundle(alg, cn, pubPem, privPem, csrPem, certPem, fingerprint);
    }

    private static void AddDevExtensions(CertificateRequest req, string cn)
    {
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));

        var san = new SubjectAlternativeNameBuilder();
        if (IPAddress.TryParse(cn, out IPAddress? ip))
        {
            san.AddIpAddress(ip);
        }
        else
        {
            san.AddDnsName(cn);
            if (!cn.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            {
                san.AddDnsName("localhost");
            }
            san.AddIpAddress(IPAddress.Loopback);
        }
        req.CertificateExtensions.Add(san.Build());
    }
}
