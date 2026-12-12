using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StaySphere.Application.Engagement;
using StaySphere.Contracts.Engagement;

namespace StaySphere.UnitTests.Engagement;

public sealed class WebPushCryptoTests
{
    private static byte[] B(string base64Url) => WebPushCrypto.FromBase64Url(base64Url);

    private static ECDiffieHellman KeyPair(string publicKey, string privateKey)
    {
        var p = WebPushCrypto.PublicParameters(B(publicKey));
        p.D = B(privateKey);
        return ECDiffieHellman.Create(p);
    }

    [Fact]
    public void Matches_the_RFC_8291_example()
    {
        // RFC 8291, Appendix A.
        using var server = KeyPair("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8",
            "yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw");
        var body = WebPushCrypto.Encrypt(
            B("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4"),
            B("BTBZMqHH6r4Tts7J_aSIgg"),
            Encoding.ASCII.GetBytes("When I grow up, I want to be a watermelon"),
            server, B("DGv6ra1nlYgDCS1FRnbzlw"));

        WebPushCrypto.ToBase64Url(body).ShouldBe(
            "DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN");
    }

    [Fact]
    public void A_browser_can_decrypt_what_is_sent()
    {
        using var browser = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var uaPublic = WebPushCrypto.PublicPoint(browser);
        var auth = RandomNumberGenerator.GetBytes(16);
        var payload = JsonSerializer.SerializeToUtf8Bytes(new PushPayload(Guid.NewGuid(), "message", "Ana sent a message", "Olá! Chegamos às 15h 🙂", "/messages/1"));

        var body = WebPushCrypto.Encrypt(uaPublic, auth, payload);

        Decrypt(browser, uaPublic, auth, body).ShouldBe(payload);
        // Fresh salt and sender key every time.
        WebPushCrypto.Encrypt(uaPublic, auth, payload).ShouldNotBe(body);
    }

    [Fact]
    public void Refuses_payloads_over_the_push_size_limit()
    {
        using var browser = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        Should.Throw<ArgumentException>(() =>
            WebPushCrypto.Encrypt(WebPushCrypto.PublicPoint(browser), new byte[16], new byte[WebPushCrypto.MaxPlaintext + 1]));
        WebPushCrypto.Encrypt(WebPushCrypto.PublicPoint(browser), new byte[16], new byte[WebPushCrypto.MaxPlaintext]).Length.ShouldBe(4096);
    }

    [Fact]
    public void Vapid_tokens_are_ES256_JWTs_for_the_push_service()
    {
        var (publicKey, privateKey) = WebPushCrypto.GenerateVapidKeys();
        B(publicKey).Length.ShouldBe(65);
        B(privateKey).Length.ShouldBe(32);
        using var key = WebPushCrypto.VapidKey(publicKey, privateKey);
        var expires = new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);

        var token = WebPushCrypto.VapidToken("https://fcm.googleapis.com", "mailto:ops@example.com", expires, key);

        var parts = token.Split('.');
        parts.Length.ShouldBe(3);
        using var header = JsonDocument.Parse(B(parts[0]));
        header.RootElement.GetProperty("alg").GetString().ShouldBe("ES256");
        using var claims = JsonDocument.Parse(B(parts[1]));
        claims.RootElement.GetProperty("aud").GetString().ShouldBe("https://fcm.googleapis.com");
        claims.RootElement.GetProperty("sub").GetString().ShouldBe("mailto:ops@example.com");
        claims.RootElement.GetProperty("exp").GetInt64().ShouldBe(expires.ToUnixTimeSeconds());

        using var verifier = ECDsa.Create(WebPushCrypto.PublicParameters(B(publicKey)));
        verifier.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), B(parts[2]), HashAlgorithmName.SHA256).ShouldBeTrue();
    }

    [Fact]
    public void Rejects_a_private_key_of_the_wrong_size()
    {
        var (publicKey, _) = WebPushCrypto.GenerateVapidKeys();
        Should.Throw<CryptographicException>(() => WebPushCrypto.VapidKey(publicKey, WebPushCrypto.ToBase64Url(new byte[16])));
    }

    /// <summary>The receiving side of RFC 8291, written independently of the sender.</summary>
    private static byte[] Decrypt(ECDiffieHellman browser, byte[] uaPublic, byte[] authSecret, byte[] body)
    {
        var salt = body[..16];
        BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16, 4)).ShouldBe(4096u);
        var idLength = body[20];
        var asPublic = body[21..(21 + idLength)];
        var cipher = body[(21 + idLength)..];

        using var sender = ECDiffieHellman.Create(WebPushCrypto.PublicParameters(asPublic));
        var ecdh = browser.DeriveRawSecretAgreement(sender.PublicKey);
        var prkKey = HMACSHA256.HashData(authSecret, ecdh);
        var keyInfo = Encoding.ASCII.GetBytes("WebPush: info\0").Concat(uaPublic).Concat(asPublic).Append((byte)1).ToArray();
        var ikm = HMACSHA256.HashData(prkKey, keyInfo);
        var prk = HMACSHA256.HashData(salt, ikm);
        var cek = HMACSHA256.HashData(prk, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0\u0001"))[..16];
        var nonce = HMACSHA256.HashData(prk, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0\u0001"))[..12];

        var plain = new byte[cipher.Length - 16];
        using var aes = new AesGcm(cek, 16);
        aes.Decrypt(nonce, cipher[..^16], cipher[^16..], plain);
        plain[^1].ShouldBe((byte)2);
        return plain[..^1];
    }
}

public sealed class PushRulesTests
{
    private static readonly string[] Hosts = PushOptions.DefaultAllowedHosts;
    private static readonly (string P256dh, string Auth) Keys = NewKeys();

    private static (string, string) NewKeys()
    {
        using var k = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return (WebPushCrypto.ToBase64Url(WebPushCrypto.PublicPoint(k)), WebPushCrypto.ToBase64Url(RandomNumberGenerator.GetBytes(16)));
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc:def")]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/gAAAA")]
    [InlineData("https://web.push.apple.com/QGuQyavXutnMH")]
    [InlineData("https://wns2-par02p.notify.windows.com/w/?token=BQYAAA")]
    public void Accepts_browser_push_services(string endpoint) =>
        PushRules.Validate(endpoint, Keys.P256dh, Keys.Auth, Hosts).ShouldBeNull();

    [Theory]
    [InlineData("http://fcm.googleapis.com/fcm/send/abc")]          // not https
    [InlineData("https://fcm.googleapis.com:8443/fcm/send/abc")]    // other port
    [InlineData("https://user:pw@fcm.googleapis.com/fcm/send/abc")] // credentials
    [InlineData("https://localhost/push")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://evil-fcm.googleapis.com.attacker.net/x")]
    [InlineData("https://notify.windows.com.evil.net/x")]
    [InlineData("https://notify.windows.com/x")]                   // "*.notify.windows.com" means a subdomain
    [InlineData("not a url")]
    [InlineData("")]
    public void Refuses_anything_else(string endpoint) =>
        PushRules.Validate(endpoint, Keys.P256dh, Keys.Auth, Hosts)!.Code.ShouldBe("push.endpoint");

    [Fact]
    public void Refuses_invalid_keys()
    {
        const string endpoint = "https://fcm.googleapis.com/fcm/send/abc";
        PushRules.Validate(endpoint, "not-a-key", Keys.Auth, Hosts)!.Code.ShouldBe("push.keys");
        PushRules.Validate(endpoint, Keys.P256dh, WebPushCrypto.ToBase64Url(new byte[8]), Hosts)!.Code.ShouldBe("push.keys");
        // 65 bytes with the right prefix but not a point on the curve.
        var offCurve = new byte[65];
        offCurve[0] = 4;
        offCurve[64] = 7;
        PushRules.Validate(endpoint, WebPushCrypto.ToBase64Url(offCurve), Keys.Auth, Hosts)!.Code.ShouldBe("push.keys");
    }

    [Fact]
    public void Shortens_long_messages_to_fit_a_push()
    {
        var fitted = PushRules.Fit(new PushPayload(null, "message", new string('t', 300), new string('b', 5000), "/messages"));
        fitted.Title.Length.ShouldBe(120);
        fitted.Body.Length.ShouldBe(600);
        fitted.Body.ShouldEndWith("…");
        JsonSerializer.SerializeToUtf8Bytes(fitted).Length.ShouldBeLessThan(WebPushCrypto.MaxPlaintext);
    }

    [Fact]
    public void Cleans_device_labels()
    {
        PushRules.CleanDevice("  Chrome on Android\n\u0007 ").ShouldBe("Chrome on Android");
        PushRules.CleanDevice(new string('x', 100))!.Length.ShouldBe(PushRules.MaxDeviceLength);
        PushRules.CleanDevice("   ").ShouldBeNull();
    }
}
