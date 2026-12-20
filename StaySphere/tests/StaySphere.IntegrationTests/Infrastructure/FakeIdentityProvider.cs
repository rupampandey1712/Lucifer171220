using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace StaySphere.IntegrationTests.Infrastructure;

/// <summary>Ways a provider's answer can be wrong; each must be refused.</summary>
public enum IdTokenTamper
{
    None,
    WrongNonce,
    WrongAudience,
    SignedByAnotherKey,
    Expired,
    WrongIssuer,
}

/// <summary>
/// Google, Microsoft and GitHub in one in-process fake: discovery, JWKS, token endpoint (with PKCE checks) and the GitHub
/// user API. ID tokens are really signed, so the API's validation code runs for real.
/// </summary>
public sealed class FakeIdentityProvider
{
    public const string GoogleAuthority = "https://google.idp.test";
    public const string MicrosoftBase = "https://microsoft.idp.test";
    public const string MicrosoftAuthority = MicrosoftBase + "/common/v2.0";
    public const string GitHubBase = "https://github.idp.test";
    public const string ClientSecret = "test-client-secret";
    public const string TenantId = "9c1a8f2e-0000-4000-8000-000000000001";

    private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = "test-key" };
    private readonly RsaSecurityKey _otherKey = new(RSA.Create(2048)) { KeyId = "test-key" };
    private readonly ConcurrentDictionary<string, Grant> _grants = new();

    public static string ClientIdFor(string provider) => $"{provider}-client";

    public sealed record GitHubEmail(string Email, bool Primary, bool Verified);

    private sealed record Grant(string Provider, string Subject, string? Email, bool EmailVerified, string? Name, string Nonce,
        string CodeChallenge, string RedirectUri, string ClientId, IdTokenTamper Tamper, IReadOnlyList<GitHubEmail> GitHubEmails);

    /// <summary>Plays the user approving the sign-in at the provider; returns the authorization code.</summary>
    public string Approve(string provider, string authorizationUrl, string subject, string? email, bool emailVerified = true,
        string? name = null, IdTokenTamper tamper = IdTokenTamper.None, IReadOnlyList<GitHubEmail>? gitHubEmails = null)
    {
        var query = QueryHelpers.ParseQuery(new Uri(authorizationUrl).Query);
        query["code_challenge_method"].ToString().ShouldBe("S256");
        var code = $"code-{Guid.NewGuid():N}";
        _grants[code] = new Grant(provider, subject, email, emailVerified, name, query.GetValueOrDefault("nonce").ToString(), query["code_challenge"].ToString(),
            query["redirect_uri"].ToString(), query["client_id"].ToString(), tamper, gitHubEmails ?? []);
        return code;
    }

    public HttpMessageHandler CreateHandler() => new Handler(this);

    private sealed class Handler(FakeIdentityProvider idp) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            var form = request.Content is null ? [] : QueryHelpers.ParseQuery(await request.Content.ReadAsStringAsync(ct));
            return url switch
            {
                GoogleAuthority + "/.well-known/openid-configuration" => Json(Discovery(GoogleAuthority, GoogleAuthority)),
                MicrosoftAuthority + "/.well-known/openid-configuration" => Json(Discovery(MicrosoftAuthority, MicrosoftBase + "/{tenantid}/v2.0")),
                GoogleAuthority + "/jwks" or MicrosoftAuthority + "/jwks" => Json(idp.Jwks()),
                GoogleAuthority + "/token" => idp.OidcToken("google", form),
                MicrosoftAuthority + "/token" => idp.OidcToken("microsoft", form),
                GitHubBase + "/login/oauth/access_token" => idp.GitHubToken(form),
                GitHubBase + "/api/user" => idp.GitHubApi(request, g => new { id = long.Parse(g.Subject), login = "octo-" + g.Subject, name = g.Name }),
                GitHubBase + "/api/user/emails" => idp.GitHubApi(request, g => g.GitHubEmails.Select(e => new { email = e.Email, primary = e.Primary, verified = e.Verified })),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        }
    }

    private static object Discovery(string authority, string issuer) => new Dictionary<string, object>
    {
        ["issuer"] = issuer,
        ["authorization_endpoint"] = authority + "/authorize",
        ["token_endpoint"] = authority + "/token",
        ["jwks_uri"] = authority + "/jwks",
        ["response_types_supported"] = new[] { "code" },
        ["subject_types_supported"] = new[] { "public" },
        ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
    };

    private object Jwks()
    {
        var p = _key.Rsa.ExportParameters(false);
        return new { keys = new[] { new { kty = "RSA", use = "sig", alg = "RS256", kid = _key.KeyId, n = Base64UrlEncoder.Encode(p.Modulus), e = Base64UrlEncoder.Encode(p.Exponent) } } };
    }

    private Grant? Redeem(string provider, Dictionary<string, Microsoft.Extensions.Primitives.StringValues> form)
    {
        if (!_grants.TryRemove(form.GetValueOrDefault("code").ToString(), out var grant)) return null; // codes are single-use
        var verifier = form.GetValueOrDefault("code_verifier").ToString();
        var challenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var ok = grant.Provider == provider && challenge == grant.CodeChallenge
            && form.GetValueOrDefault("redirect_uri").ToString() == grant.RedirectUri
            && form.GetValueOrDefault("client_id").ToString() == ClientIdFor(provider)
            && form.GetValueOrDefault("client_secret").ToString() == ClientSecret;
        return ok ? grant : null;
    }

    private HttpResponseMessage OidcToken(string provider, Dictionary<string, Microsoft.Extensions.Primitives.StringValues> form)
    {
        var grant = Redeem(provider, form);
        if (grant is null) return Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest);

        var now = DateTime.UtcNow;
        var claims = new Dictionary<string, object> { ["sub"] = grant.Subject, ["nonce"] = grant.Tamper == IdTokenTamper.WrongNonce ? "someone-elses-nonce" : grant.Nonce };
        if (grant.Email is not null) claims["email"] = grant.Email;
        if (grant.Name is not null) claims["name"] = grant.Name;
        if (provider == "google") claims["email_verified"] = grant.EmailVerified;
        if (provider == "microsoft") claims["tid"] = TenantId;
        var issuer = grant.Tamper == IdTokenTamper.WrongIssuer ? "https://evil.idp.test"
            : provider == "google" ? GoogleAuthority : $"{MicrosoftBase}/{TenantId}/v2.0";
        var idToken = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = grant.Tamper == IdTokenTamper.WrongAudience ? "another-app" : grant.ClientId,
            Claims = claims,
            IssuedAt = grant.Tamper == IdTokenTamper.Expired ? now.AddHours(-2) : now,
            NotBefore = grant.Tamper == IdTokenTamper.Expired ? now.AddHours(-2) : now,
            Expires = grant.Tamper == IdTokenTamper.Expired ? now.AddHours(-1) : now.AddMinutes(5),
            SigningCredentials = new SigningCredentials(grant.Tamper == IdTokenTamper.SignedByAnotherKey ? _otherKey : _key, SecurityAlgorithms.RsaSha256),
        });
        return Json(new { id_token = idToken, access_token = "opaque", token_type = "Bearer", expires_in = 3600 });
    }

    private readonly ConcurrentDictionary<string, Grant> _gitHubTokens = new();

    private HttpResponseMessage GitHubToken(Dictionary<string, Microsoft.Extensions.Primitives.StringValues> form)
    {
        var grant = Redeem("github", form);
        // GitHub answers 200 with an error body.
        if (grant is null) return Json(new { error = "bad_verification_code" });
        var token = $"gho_{Guid.NewGuid():N}";
        _gitHubTokens[token] = grant;
        return Json(new { access_token = token, token_type = "bearer", scope = "read:user,user:email" });
    }

    private HttpResponseMessage GitHubApi(HttpRequestMessage request, Func<Grant, object> body) =>
        request.Headers.Authorization?.Parameter is { } token && _gitHubTokens.TryGetValue(token, out var grant)
            ? Json(body(grant))
            : new HttpResponseMessage(HttpStatusCode.Unauthorized);

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = JsonContent.Create(body) };
}
