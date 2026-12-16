using System;
using System.Security.Cryptography;
using Toolbox.Extension.CryptoQrStudio.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class CryptoQrStudioCoreTests
{
    [Fact]
    public void QrCodeGenerator_EncodesMatrixSvgAndValidPng()
    {
        string wifi = QrCodeGenerator.BuildWifiPayload("ToolboxNet", "s3cr3t!", "WPA", hidden: false);
        Assert.StartsWith("WIFI:T:WPA;S:ToolboxNet;", wifi);

        QrMatrix matrix = QrCodeGenerator.Encode("https://github.com/winui-toolbox", QrEccLevel.M);
        Assert.True(matrix.Size >= 21);
        // Top-left 7x7 finder pattern outer ring is dark
        Assert.True(matrix.Modules[0, 0]);
        Assert.True(matrix.Modules[0, 6]);
        Assert.True(matrix.Modules[6, 0]);

        string svg = QrCodeGenerator.ToSvg(matrix);
        Assert.Contains("<svg", svg);

        byte[] png = QrCodeGenerator.ToPng(matrix, (0, 0, 0), (255, 255, 255));
        Assert.True(png.Length > 32);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
    }

    [Fact]
    public void AsymmetricAndSymmetricCryptoServices_GenerateKeysCsrCertAndEncryptVerify()
    {
        GeneratedKeyBundle rsaBundle = AsymmetricKeyService.GenerateBundle(KeyAlgorithm.Rsa2048, "localhost");
        Assert.Contains("BEGIN PUBLIC KEY", rsaBundle.PublicKeyPem);
        Assert.Contains("BEGIN PRIVATE KEY", rsaBundle.PrivateKeyPem);
        Assert.Contains("BEGIN CERTIFICATE REQUEST", rsaBundle.CsrPem);
        Assert.Contains("BEGIN CERTIFICATE", rsaBundle.CertificatePem);

        GeneratedKeyBundle ecdsaBundle = AsymmetricKeyService.GenerateBundle(KeyAlgorithm.EcdsaP256, "dev.local");
        Assert.Contains("BEGIN PRIVATE KEY", ecdsaBundle.PrivateKeyPem);

        // AES-256-GCM round-trip + tamper rejection
        string envelope = SymmetricCryptoService.EncryptAesGcm("Top Secret Payload", "passphrase-123", iterations: 1000);
        Assert.Equal("Top Secret Payload", SymmetricCryptoService.DecryptAesGcm(envelope, "passphrase-123", iterations: 1000));
        Assert.ThrowsAny<CryptographicException>(() =>
            SymmetricCryptoService.DecryptAesGcm(envelope, "wrong-passphrase", iterations: 1000));

        string hmac = SymmetricCryptoService.ComputeHmacHex("hello", "key", HmacAlgorithm.Sha256);
        Assert.True(SymmetricCryptoService.VerifyHmacHex("hello", "key", hmac, HmacAlgorithm.Sha256));
        Assert.False(SymmetricCryptoService.VerifyHmacHex("hello!", "key", hmac, HmacAlgorithm.Sha256));

        string pwHash = SymmetricCryptoService.HashPassword("hunter2", iterations: 1000);
        Assert.True(SymmetricCryptoService.VerifyPassword("hunter2", pwHash));
        Assert.False(SymmetricCryptoService.VerifyPassword("wrong", pwHash));
    }
}
