using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StaySphere.Application.Engagement;

/// <summary>Web Push (VAPID) settings. Push is off until both keys are set.</summary>
public sealed class PushOptions
{
    public const string Section = "Push";

    /// <summary>Browser push services the API may deliver to. The server POSTs to subscription endpoints, so only these hosts are accepted (no SSRF).</summary>
    public static readonly string[] DefaultAllowedHosts =
        ["fcm.googleapis.com", "updates.push.services.mozilla.com", "push.services.mozilla.com", "web.push.apple.com", "*.push.apple.com", "*.notify.windows.com"];

    /// <summary>VAPID public key: the uncompressed P-256 point (65 bytes), base64url.</summary>
    public string? PublicKey { get; set; }
    /// <summary>VAPID private key: the P-256 scalar (32 bytes), base64url.</summary>
    public string? PrivateKey { get; set; }
    /// <summary>Contact for push services (mailto: or https:), sent in the VAPID token.</summary>
    public string Subject { get; set; } = "mailto:support@staysphere.local";
    /// <summary>Overrides <see cref="DefaultAllowedHosts"/>; "*.example.com" matches subdomains.</summary>
    public string[]? AllowedHosts { get; set; }
    /// <summary>How long a push service keeps a message for an offline device.</summary>
    public int TtlSeconds { get; set; } = 24 * 3600;

    public bool Enabled => !string.IsNullOrWhiteSpace(PublicKey) && !string.IsNullOrWhiteSpace(PrivateKey);
    public IReadOnlyList<string> EffectiveAllowedHosts => AllowedHosts is { Length: > 0 } ? AllowedHosts : DefaultAllowedHosts;
}

public enum PushOutcome { Delivered, Gone, Failed }

/// <summary>Where a push goes and the keys it's encrypted to (base64url, as the browser reports them).</summary>
public sealed record PushTarget(string Endpoint, string P256dh, string Auth);

/// <summary>Delivers one encrypted push message to a browser push service.</summary>
public interface IPushSender
{
    Task<PushOutcome> SendAsync(PushTarget target, Contracts.Engagement.PushPayload payload, bool urgent, CancellationToken ct);
}

public sealed record PushRequest(Guid UserId, Contracts.Engagement.PushPayload Payload, bool Urgent);

/// <summary>Hands pushes to a background sender so a slow push service never delays the request that caused them.</summary>
public interface IPushQueue
{
    bool TryEnqueue(PushRequest request);
}

/// <summary>
/// Web Push message encryption (RFC 8291, aes128gcm per RFC 8188) and VAPID tokens (RFC 8292).
/// Pure functions so they can be tested without a push service.
/// </summary>
public static class WebPushCrypto
{
    public const int RecordSize = 4096;
    /// <summary>Push services accept at least 4096 bytes of body; header (86) + tag (16) + delimiter leave this much for the payload.</summary>
    public const int MaxPlaintext = RecordSize - 86 - 16 - 1;

    public static byte[] FromBase64Url(string value)
    {
        try { return Base64Url.DecodeFromChars(value.Trim()); }
        catch (FormatException) { return []; }
    }

    public static string ToBase64Url(ReadOnlySpan<byte> bytes) => Base64Url.EncodeToString(bytes);

    /// <summary>True when <paramref name="p256dh"/> is a valid uncompressed P-256 point and <paramref name="auth"/> is 16 bytes.</summary>
    public static bool AreValidKeys(string p256dh, string auth)
    {
        var point = FromBase64Url(p256dh);
        if (point.Length != 65 || point[0] != 0x04 || FromBase64Url(auth).Length != 16) return false;
        try
        {
            using var key = ECDiffieHellman.Create(PublicParameters(point));
            return true;
        }
        catch (CryptographicException) { return false; }
    }

    /// <summary>Encrypts <paramref name="plaintext"/> for the browser holding the private half of <paramref name="uaPublic"/>.</summary>
    /// <param name="serverKey">Ephemeral sender key; a fresh one per message unless a test supplies it.</param>
    /// <param name="salt">16 random bytes unless a test supplies them.</param>
    public static byte[] Encrypt(byte[] uaPublic, byte[] authSecret, ReadOnlySpan<byte> plaintext, ECDiffieHellman? serverKey = null, byte[]? salt = null)
    {
        if (plaintext.Length > MaxPlaintext) throw new ArgumentException($"Push payloads are limited to {MaxPlaintext} bytes.", nameof(plaintext));
        var ownsKey = serverKey is null;
        serverKey ??= ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        try
        {
            salt ??= RandomNumberGenerator.GetBytes(16);
            var asPublic = PublicPoint(serverKey);
            using var ua = ECDiffieHellman.Create(PublicParameters(uaPublic));
            var ecdhSecret = serverKey.DeriveRawSecretAgreement(ua.PublicKey);

            // IKM = HKDF(auth_secret, ecdh_secret, "WebPush: info" || 0x00 || ua_public || as_public, 32)
            var keyInfo = Concat(Encoding.ASCII.GetBytes("WebPush: info\0"), uaPublic, asPublic);
            var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, ecdhSecret, 32, authSecret, keyInfo);
            var cek = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 16, salt, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
            var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 12, salt, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));

            // A single record: plaintext || 0x02 (last-record delimiter), no padding.
            var padded = new byte[plaintext.Length + 1];
            plaintext.CopyTo(padded);
            padded[^1] = 0x02;
            var cipher = new byte[padded.Length];
            var tag = new byte[16];
            using (var aes = new AesGcm(cek, 16)) aes.Encrypt(nonce, padded, cipher, tag);

            // Header: salt(16) || rs(4, big-endian) || idlen(1) || keyid (the sender's public key)
            var header = new byte[16 + 4 + 1 + asPublic.Length];
            salt.CopyTo(header, 0);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(16), RecordSize);
            header[20] = (byte)asPublic.Length;
            asPublic.CopyTo(header, 21);
            return Concat(header, cipher, tag);
        }
        finally
        {
            if (ownsKey) serverKey.Dispose();
        }
    }

    /// <summary>A VAPID JWT (ES256) for the push service at <paramref name="audience"/> (scheme://host).</summary>
    public static string VapidToken(string audience, string subject, DateTimeOffset expires, ECDsa signingKey)
    {
        static string Part(object value) => ToBase64Url(JsonSerializer.SerializeToUtf8Bytes(value));
        var unsigned = $"{Part(new { typ = "JWT", alg = "ES256" })}.{Part(new { aud = audience, exp = expires.ToUnixTimeSeconds(), sub = subject })}";
        // .NET signs ECDSA in IEEE P1363 (r || s), which is what JWS ES256 expects.
        var signature = signingKey.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256);
        return $"{unsigned}.{ToBase64Url(signature)}";
    }

    /// <summary>Loads the VAPID key pair from its base64url halves.</summary>
    public static ECDsa VapidKey(string publicKey, string privateKey)
    {
        var parameters = PublicParameters(FromBase64Url(publicKey));
        parameters.D = FromBase64Url(privateKey);
        if (parameters.D.Length != 32) throw new CryptographicException("Push:PrivateKey must be a base64url P-256 private key (32 bytes).");
        return ECDsa.Create(parameters);
    }

    /// <summary>Generates a VAPID key pair as (public, private) base64url strings.</summary>
    public static (string PublicKey, string PrivateKey) GenerateVapidKeys()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = key.ExportParameters(includePrivateParameters: true);
        return (ToBase64Url(Concat([0x04], p.Q.X!, p.Q.Y!)), ToBase64Url(p.D!));
    }

    public static ECParameters PublicParameters(byte[] uncompressedPoint)
    {
        if (uncompressedPoint.Length != 65 || uncompressedPoint[0] != 0x04)
            throw new CryptographicException("Expected an uncompressed P-256 public key (65 bytes).");
        return new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = uncompressedPoint[1..33], Y = uncompressedPoint[33..65] },
        };
    }

    public static byte[] PublicPoint(ECDiffieHellman key)
    {
        var q = key.ExportParameters(includePrivateParameters: false).Q;
        return Concat([0x04], q.X!, q.Y!);
    }

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }
        return result;
    }
}
