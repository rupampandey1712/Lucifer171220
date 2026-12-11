using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using StaySphere.Application.Abstractions;

namespace StaySphere.Infrastructure.Identity;

public sealed class SecretsOptions
{
    public const string Section = "Secrets";
    /// <summary>
    /// Key for encrypting stored secrets (base64 of 32 random bytes, or any long passphrase). When empty, a key is
    /// derived from Quotes:SigningKey so existing deployments work; set a dedicated one (Key Vault) in production.
    /// </summary>
    public string EncryptionKey { get; set; } = string.Empty;
}

/// <summary>AES-256-GCM. Output: "v1." + base64url(nonce | tag | ciphertext). The version prefix leaves room for key rotation.</summary>
public sealed class AesGcmSecretProtector : ISecretProtector
{
    private const string Prefix = "v1.";
    private readonly byte[] _key;

    public AesGcmSecretProtector(IOptions<SecretsOptions> secrets, IOptions<QuoteOptions> quotes)
    {
        var material = !string.IsNullOrWhiteSpace(secrets.Value.EncryptionKey) ? secrets.Value.EncryptionKey : quotes.Value.SigningKey;
        if (string.IsNullOrWhiteSpace(material) || material.Length < 16)
            throw new InvalidOperationException("Configure Secrets:EncryptionKey (or Quotes:SigningKey) with at least 16 characters.");
        _key = HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(material), 32, info: "staysphere/stored-secrets/v1"u8.ToArray());
    }

    public string Protect(string plaintext)
    {
        var plain = Encoding.UTF8.GetBytes(plaintext);
        var output = new byte[12 + 16 + plain.Length];
        var nonce = output.AsSpan(0, 12);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(nonce, plain, output.AsSpan(28), output.AsSpan(12, 16));
        return Prefix + Convert.ToBase64String(output).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public string? Unprotect(string ciphertext)
    {
        if (!ciphertext.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        try
        {
            var s = ciphertext[Prefix.Length..].Replace('-', '+').Replace('_', '/');
            var data = Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
            if (data.Length < 28) return null;
            var plain = new byte[data.Length - 28];
            using var aes = new AesGcm(_key, 16);
            aes.Decrypt(data.AsSpan(0, 12), data.AsSpan(28), data.AsSpan(12, 16), plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return null;
        }
    }
}
