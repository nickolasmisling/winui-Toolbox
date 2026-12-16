using System;
using System.Security.Cryptography;
using System.Text;

namespace Toolbox.Extension.CryptoQrStudio.Core;

public enum HmacAlgorithm
{
    Sha256,
    Sha384,
    Sha512
}

/// <summary>
/// Pure-.NET 8 BCL symmetric cryptography:
/// AES-256-GCM authenticated encryption (PBKDF2-SHA256 + 16B salt + 12B nonce + 16B tag),
/// HMAC-SHA256/384/512 sign & constant-time verify, and PBKDF2 password hashing.
/// </summary>
public static class SymmetricCryptoService
{
    private const byte EnvelopeVersion = 1;
    private const int SaltLength = 16;
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int KeyLength = 32; // AES-256

    public static string EncryptAesGcm(string plaintext, string passphrase, int iterations = 100_000)
    {
        if (string.IsNullOrEmpty(passphrase))
        {
            throw new ArgumentException("Passphrase must not be empty.", nameof(passphrase));
        }

        byte[] plainBytes = Encoding.UTF8.GetBytes(plaintext ?? string.Empty);
        byte[] salt = RandomNumberGenerator.GetBytes(SaltLength);
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceLength);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, iterations, HashAlgorithmName.SHA256, KeyLength);

        byte[] ciphertext = new byte[plainBytes.Length];
        byte[] tag = new byte[TagLength];

        using (var aes = new AesGcm(key, TagLength))
        {
            aes.Encrypt(nonce, plainBytes, ciphertext, tag);
        }

        byte[] envelope = new byte[1 + SaltLength + NonceLength + TagLength + ciphertext.Length];
        envelope[0] = EnvelopeVersion;
        Buffer.BlockCopy(salt, 0, envelope, 1, SaltLength);
        Buffer.BlockCopy(nonce, 0, envelope, 1 + SaltLength, NonceLength);
        Buffer.BlockCopy(tag, 0, envelope, 1 + SaltLength + NonceLength, TagLength);
        Buffer.BlockCopy(ciphertext, 0, envelope, 1 + SaltLength + NonceLength + TagLength, ciphertext.Length);

        return Convert.ToBase64String(envelope);
    }

    public static string DecryptAesGcm(string base64Envelope, string passphrase, int iterations = 100_000)
    {
        if (string.IsNullOrEmpty(passphrase))
        {
            throw new ArgumentException("Passphrase must not be empty.", nameof(passphrase));
        }

        byte[] envelope = Convert.FromBase64String(base64Envelope.Trim());
        int headerLen = 1 + SaltLength + NonceLength + TagLength;
        if (envelope.Length < headerLen || envelope[0] != EnvelopeVersion)
        {
            throw new CryptographicException("Invalid or unsupported AES-256-GCM envelope.");
        }

        byte[] salt = new byte[SaltLength];
        byte[] nonce = new byte[NonceLength];
        byte[] tag = new byte[TagLength];
        byte[] ciphertext = new byte[envelope.Length - headerLen];

        Buffer.BlockCopy(envelope, 1, salt, 0, SaltLength);
        Buffer.BlockCopy(envelope, 1 + SaltLength, nonce, 0, NonceLength);
        Buffer.BlockCopy(envelope, 1 + SaltLength + NonceLength, tag, 0, TagLength);
        Buffer.BlockCopy(envelope, headerLen, ciphertext, 0, ciphertext.Length);

        byte[] key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, iterations, HashAlgorithmName.SHA256, KeyLength);
        byte[] plainBytes = new byte[ciphertext.Length];

        using (var aes = new AesGcm(key, TagLength))
        {
            aes.Decrypt(nonce, ciphertext, tag, plainBytes);
        }

        return Encoding.UTF8.GetString(plainBytes);
    }

    public static string ComputeHmacHex(string message, string secretKey, HmacAlgorithm algorithm = HmacAlgorithm.Sha256)
    {
        byte[] keyBytes = Encoding.UTF8.GetBytes(secretKey ?? string.Empty);
        byte[] msgBytes = Encoding.UTF8.GetBytes(message ?? string.Empty);
        byte[] mac = algorithm switch
        {
            HmacAlgorithm.Sha256 => HMACSHA256.HashData(keyBytes, msgBytes),
            HmacAlgorithm.Sha384 => HMACSHA384.HashData(keyBytes, msgBytes),
            HmacAlgorithm.Sha512 => HMACSHA512.HashData(keyBytes, msgBytes),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm))
        };
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    public static bool VerifyHmacHex(string message, string secretKey, string expectedHex, HmacAlgorithm algorithm = HmacAlgorithm.Sha256)
    {
        if (string.IsNullOrWhiteSpace(expectedHex))
        {
            return false;
        }

        try
        {
            byte[] expectedBytes = Convert.FromHexString(expectedHex.Trim());
            byte[] keyBytes = Encoding.UTF8.GetBytes(secretKey ?? string.Empty);
            byte[] msgBytes = Encoding.UTF8.GetBytes(message ?? string.Empty);
            byte[] actualBytes = algorithm switch
            {
                HmacAlgorithm.Sha256 => HMACSHA256.HashData(keyBytes, msgBytes),
                HmacAlgorithm.Sha384 => HMACSHA384.HashData(keyBytes, msgBytes),
                HmacAlgorithm.Sha512 => HMACSHA512.HashData(keyBytes, msgBytes),
                _ => throw new ArgumentOutOfRangeException(nameof(algorithm))
            };
            return CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static string HashPassword(string password, int iterations = 100_000)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(SaltLength);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password ?? string.Empty, salt, iterations, HashAlgorithmName.SHA256, 32);
        return $"$pbkdf2-sha256${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool VerifyPassword(string password, string encodedHash)
    {
        if (string.IsNullOrWhiteSpace(encodedHash)) return false;
        string[] parts = encodedHash.Split('$', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4 || parts[0] != "pbkdf2-sha256" || !int.TryParse(parts[1], out int iterations) || iterations < 1)
        {
            return false;
        }

        try
        {
            byte[] salt = Convert.FromBase64String(parts[2]);
            byte[] expected = Convert.FromBase64String(parts[3]);
            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password ?? string.Empty, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
