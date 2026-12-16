using System;
using System.Security.Cryptography;
using Toolbox.Extension.CryptoQrStudio.Core;

static void Assert(bool cond, string msg)
{
    if (!cond) throw new InvalidOperationException($"ASSERTION FAILED: {msg}");
}

// 1. QR Code: matrix finder patterns, payload builders, SVG, PNG signature
string wifi = QrCodeGenerator.BuildWifiPayload("StudioGuest", "Pass;123", "WPA", false);
Assert(wifi == "WIFI:T:WPA;S:StudioGuest;P:Pass\\;123;;", $"Unexpected Wi-Fi payload: {wifi}");

string vcard = QrCodeGenerator.BuildVCardPayload("Ada Lovelace", "WinUI", "+1-555-0199", "ada@example.dev");
Assert(vcard.Contains("BEGIN:VCARD") && vcard.Contains("FN:Ada Lovelace") && vcard.Contains("END:VCARD"), "vCard payload invalid");

QrMatrix qr = QrCodeGenerator.Encode("https://github.com/CorentinTh/it-tools", QrEccLevel.M);
Assert(qr.Size >= 21 && qr.Version >= 1, "QR size/version invalid");
// Verify top-left 7x7 finder pattern outer ring & 3x3 center
for (int i = 0; i < 7; i++)
{
    Assert(qr.Modules[0, i] && qr.Modules[6, i] && qr.Modules[i, 0] && qr.Modules[i, 6], "Top-left finder border missing");
}
Assert(qr.Modules[3, 3] && qr.Modules[2, 2] && !qr.Modules[1, 1], "Top-left finder center/ring invalid");

string svg = QrCodeGenerator.ToSvg(qr);
Assert(svg.StartsWith("<svg xmlns=\"http://www.w3.org/2000/svg\" version=\"1.1\"") && svg.EndsWith("</svg>"), "SVG output invalid");

byte[] png = QrCodeGenerator.ToPng(qr, (0, 0, 0), (255, 255, 255));
Assert(png.Length > 100 &&
       png[0] == 0x89 && png[1] == 0x50 && png[2] == 0x4E && png[3] == 0x47 &&
       png[4] == 0x0D && png[5] == 0x0A && png[6] == 0x1A && png[7] == 0x0A,
       "PNG signature invalid");

// 2. Asymmetric Keys, CSR & Self-Signed Cert
GeneratedKeyBundle rsaBundle = AsymmetricKeyService.GenerateBundle(KeyAlgorithm.Rsa2048, "localhost");
Assert(rsaBundle.PublicKeyPem.Contains("BEGIN PUBLIC KEY"), "RSA Public PEM missing");
Assert(rsaBundle.PrivateKeyPem.Contains("BEGIN PRIVATE KEY"), "RSA Private PEM missing");
Assert(rsaBundle.CsrPem.Contains("BEGIN CERTIFICATE REQUEST"), "RSA CSR PEM missing");
Assert(rsaBundle.CertificatePem.Contains("BEGIN CERTIFICATE"), "RSA Cert PEM missing");

GeneratedKeyBundle ecBundle = AsymmetricKeyService.GenerateBundle(KeyAlgorithm.EcdsaP256, "dev.local");
Assert(ecBundle.PublicKeyPem.Contains("BEGIN PUBLIC KEY") && ecBundle.CertificatePem.Contains("BEGIN CERTIFICATE"), "ECDSA P-256 bundle invalid");

// 3. AES-256-GCM round-trip & tamper rejection
string secret = "Hello WinUI Toolbox Crypto!";
string env = SymmetricCryptoService.EncryptAesGcm(secret, "passphrase-123", iterations: 10_000);
string decrypted = SymmetricCryptoService.DecryptAesGcm(env, "passphrase-123", iterations: 10_000);
Assert(decrypted == secret, "AES-256-GCM round-trip mismatch");

byte[] rawEnv = Convert.FromBase64String(env);
rawEnv[^1] ^= 0xFF;
string tamperedEnv = Convert.ToBase64String(rawEnv);
bool threw = false;
try
{
    SymmetricCryptoService.DecryptAesGcm(tamperedEnv, "passphrase-123", iterations: 10_000);
}
catch (CryptographicException)
{
    threw = true;
}
Assert(threw, "AES-256-GCM did not reject tampered ciphertext");

// 4. HMAC & PBKDF2
string mac = SymmetricCryptoService.ComputeHmacHex("msg", "key", HmacAlgorithm.Sha256);
Assert(SymmetricCryptoService.VerifyHmacHex("msg", "key", mac, HmacAlgorithm.Sha256), "HMAC verify failed");
Assert(!SymmetricCryptoService.VerifyHmacHex("msg2", "key", mac, HmacAlgorithm.Sha256), "HMAC false positive");

string hash = SymmetricCryptoService.HashPassword("pw123", iterations: 10_000);
Assert(SymmetricCryptoService.VerifyPassword("pw123", hash), "PBKDF2 verify failed");
Assert(!SymmetricCryptoService.VerifyPassword("wrong", hash), "PBKDF2 false positive");

Console.WriteLine("ALL_CRYPTO_QR_SMOKE_CHECKS_PASSED");
