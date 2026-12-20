using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using StaySphere.Application.Abstractions;
using StaySphere.Domain.Common;

namespace StaySphere.Infrastructure.Identity;

/// <summary>Client credentials for one provider. A provider is offered only when both are set.</summary>
public sealed class ExternalProviderOptions
{
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    /// <summary>OpenID Connect issuer base (discovery document lives under it). Only tests change it.</summary>
    public string? Authority { get; set; }
    /// <summary>GitHub only: override the OAuth and API hosts (tests).</summary>
    public string? AuthorizeUrl { get; set; }
    public string? TokenUrl { get; set; }
    public string? ApiBaseUrl { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}

public sealed class ExternalAuthOptions
{
    public const string Section = "Auth:External";
    public const string HttpClientName = "external-auth";
    public ExternalProviderOptions Google { get; set; } = new();
    public ExternalProviderOptions Microsoft { get; set; } = new();
    public ExternalProviderOptions GitHub { get; set; } = new();
}

/// <summary>
/// Google and Microsoft sign-in (OpenID Connect). The ID token is validated here, not trusted because it came over TLS:
/// signature against the provider's published keys, issuer, audience (our client id), lifetime and our nonce.
/// </summary>
public sealed class OidcIdentityProvider : IExternalIdentityProvider
{
    private readonly ExternalProviderOptions _options;
    private readonly IHttpClientFactory _http;
    private readonly bool _trustEmailVerified;
    private readonly string[] _extraIssuers;
    private readonly ConfigurationManager<OpenIdConnectConfiguration> _discovery;

    private OidcIdentityProvider(string key, string displayName, ExternalProviderOptions options, IHttpClientFactory http,
        bool trustEmailVerified, string[] extraIssuers)
    {
        Key = key;
        DisplayName = displayName;
        _options = options;
        _http = http;
        _trustEmailVerified = trustEmailVerified;
        _extraIssuers = extraIssuers;
        var metadata = $"{options.Authority!.TrimEnd('/')}/.well-known/openid-configuration";
        _discovery = new ConfigurationManager<OpenIdConnectConfiguration>(metadata, new OpenIdConnectConfigurationRetriever(),
            new HttpDocumentRetriever(http.CreateClient(ExternalAuthOptions.HttpClientName)) { RequireHttps = true });
    }

    public string Key { get; }
    public string DisplayName { get; }

    /// <summary>Google vouches for <c>email_verified</c>; Gmail addresses are always verified.</summary>
    public static OidcIdentityProvider Google(ExternalProviderOptions o, IHttpClientFactory http)
    {
        o.Authority ??= "https://accounts.google.com";
        return new OidcIdentityProvider("google", "Google", o, http, trustEmailVerified: true, ["accounts.google.com"]);
    }

    /// <summary>
    /// Personal and work/school Microsoft accounts ("common" tenant). Their email claim is not verified by Microsoft and can
    /// be set by a tenant admin (the "nOAuth" problem), so it never joins an existing account.
    /// </summary>
    public static OidcIdentityProvider Microsoft(ExternalProviderOptions o, IHttpClientFactory http)
    {
        o.Authority ??= "https://login.microsoftonline.com/common/v2.0";
        return new OidcIdentityProvider("microsoft", "Microsoft", o, http, trustEmailVerified: false, []);
    }

    public async Task<string> GetAuthorizationUrlAsync(ExternalAuthorization request, CancellationToken ct)
    {
        var config = await _discovery.GetConfigurationAsync(ct);
        return QueryHelpers.AddQueryString(config.AuthorizationEndpoint, new Dictionary<string, string?>
        {
            ["client_id"] = _options.ClientId,
            ["redirect_uri"] = request.RedirectUri,
            ["response_type"] = "code",
            ["scope"] = "openid email profile",
            ["state"] = request.State,
            ["nonce"] = request.Nonce,
            ["code_challenge"] = request.CodeChallenge,
            ["code_challenge_method"] = "S256",
            ["prompt"] = "select_account",
        });
    }

    public async Task<Result<ExternalIdentity>> RedeemAsync(string code, string codeVerifier, string nonce, string redirectUri, CancellationToken ct)
    {
        var config = await _discovery.GetConfigurationAsync(ct);
        using var response = await _http.CreateClient(ExternalAuthOptions.HttpClientName).PostAsync(config.TokenEndpoint,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["client_id"] = _options.ClientId,
                ["client_secret"] = _options.ClientSecret,
                ["code_verifier"] = codeVerifier,
            }), ct);
        if (!response.IsSuccessStatusCode)
            return Error.Unauthorized("external.token_exchange", $"The provider refused the code ({(int)response.StatusCode}).");
        var tokens = await response.Content.ReadFromJsonAsync<TokenResponse>(ct);
        if (string.IsNullOrEmpty(tokens?.IdToken)) return Error.Unauthorized("external.no_id_token", "The provider sent no ID token.");

        var validation = await ValidateAsync(tokens.IdToken, config);
        if (!validation.IsValid && validation.Exception is SecurityTokenSignatureKeyNotFoundException)
        {
            // The provider rotated its keys since we cached them: refresh once and retry.
            _discovery.RequestRefresh();
            validation = await ValidateAsync(tokens.IdToken, await _discovery.GetConfigurationAsync(ct));
        }
        if (!validation.IsValid)
            return Error.Unauthorized("external.invalid_id_token", validation.Exception?.GetType().Name ?? "invalid");

        var token = (JsonWebToken)validation.SecurityToken;
        if (!token.TryGetClaim("nonce", out var tokenNonce)
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(tokenNonce.Value), Encoding.UTF8.GetBytes(nonce)))
            return Error.Unauthorized("external.nonce", "The ID token was not issued for this sign-in.");

        var email = Claim(token, "email") ?? (Claim(token, "preferred_username") is { } upn && upn.Contains('@') ? upn : null);
        var verified = _trustEmailVerified && Claim(token, "email_verified") is { } v && v.Equals("true", StringComparison.OrdinalIgnoreCase);
        return new ExternalIdentity(token.Subject, email, verified, Claim(token, "name"));
    }

    private Task<TokenValidationResult> ValidateAsync(string idToken, OpenIdConnectConfiguration config) =>
        new JsonWebTokenHandler().ValidateTokenAsync(idToken, new TokenValidationParameters
        {
            ValidAudience = _options.ClientId,
            IssuerSigningKeys = config.SigningKeys,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256, SecurityAlgorithms.EcdsaSha256],
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromMinutes(2),
            // Microsoft's multi-tenant issuer is a template: https://login.microsoftonline.com/{tenantid}/v2.0
            IssuerValidator = (issuer, token, _) =>
            {
                var tenant = token is JsonWebToken jwt && jwt.TryGetClaim("tid", out var tid) ? tid.Value : null;
                var expected = tenant is null ? config.Issuer : config.Issuer.Replace("{tenantid}", tenant, StringComparison.Ordinal);
                return issuer == expected || _extraIssuers.Contains(issuer)
                    ? issuer
                    : throw new SecurityTokenInvalidIssuerException("Unexpected issuer.");
            },
        });

    private static string? Claim(JsonWebToken token, string type) =>
        token.TryGetClaim(type, out var claim) && !string.IsNullOrWhiteSpace(claim.Value) ? claim.Value : null;

    private sealed record TokenResponse([property: JsonPropertyName("id_token")] string? IdToken);
}

/// <summary>
/// GitHub sign-in (OAuth 2.0 with PKCE; GitHub has no OpenID Connect for users). The identity comes from the API with the
/// access token, which is used once and discarded. Only addresses GitHub marks verified count as verified.
/// </summary>
public sealed class GitHubIdentityProvider(ExternalProviderOptions options, IHttpClientFactory http) : IExternalIdentityProvider
{
    public string Key => "github";
    public string DisplayName => "GitHub";

    private string AuthorizeUrl => options.AuthorizeUrl ?? "https://github.com/login/oauth/authorize";
    private string TokenUrl => options.TokenUrl ?? "https://github.com/login/oauth/access_token";
    private string ApiBase => (options.ApiBaseUrl ?? "https://api.github.com").TrimEnd('/');

    public Task<string> GetAuthorizationUrlAsync(ExternalAuthorization request, CancellationToken ct) =>
        Task.FromResult(QueryHelpers.AddQueryString(AuthorizeUrl, new Dictionary<string, string?>
        {
            ["client_id"] = options.ClientId,
            ["redirect_uri"] = request.RedirectUri,
            ["scope"] = "read:user user:email",
            ["state"] = request.State,
            ["code_challenge"] = request.CodeChallenge,
            ["code_challenge_method"] = "S256",
        }));

    public async Task<Result<ExternalIdentity>> RedeemAsync(string code, string codeVerifier, string nonce, string redirectUri, CancellationToken ct)
    {
        var client = http.CreateClient(ExternalAuthOptions.HttpClientName);
        using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = options.ClientId,
                ["client_secret"] = options.ClientSecret,
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["code_verifier"] = codeVerifier,
            }),
        };
        tokenRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var tokenResponse = await client.SendAsync(tokenRequest, ct);
        var token = tokenResponse.IsSuccessStatusCode ? await tokenResponse.Content.ReadFromJsonAsync<GitHubToken>(ct) : null;
        if (string.IsNullOrEmpty(token?.AccessToken))
            return Error.Unauthorized("external.token_exchange", token?.Error ?? $"HTTP {(int)tokenResponse.StatusCode}");

        var user = await GetAsync<GitHubUser>(client, "/user", token.AccessToken, ct);
        if (user is null || user.Id <= 0) return Error.Unauthorized("external.profile", "GitHub did not return the profile.");
        var emails = await GetAsync<List<GitHubEmail>>(client, "/user/emails", token.AccessToken, ct) ?? [];
        var best = emails.Where(e => e.Verified).OrderByDescending(e => e.Primary).FirstOrDefault();
        return new ExternalIdentity(user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), best?.Email, best is not null,
            string.IsNullOrWhiteSpace(user.Name) ? user.Login : user.Name);
    }

    private async Task<T?> GetAsync<T>(HttpClient client, string path, string accessToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiBase + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.ParseAdd("StaySphere");
        using var response = await client.SendAsync(request, ct);
        return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<T>(ct) : default;
    }

    private sealed record GitHubToken([property: JsonPropertyName("access_token")] string? AccessToken, [property: JsonPropertyName("error")] string? Error);
    private sealed record GitHubUser([property: JsonPropertyName("id")] long Id, [property: JsonPropertyName("login")] string Login, [property: JsonPropertyName("name")] string? Name);
    private sealed record GitHubEmail([property: JsonPropertyName("email")] string Email, [property: JsonPropertyName("primary")] bool Primary, [property: JsonPropertyName("verified")] bool Verified);
}

/// <summary>
/// AES-256-GCM over the sign-in state, with a key derived (HKDF) from the JWT signing key, so every API instance can read
/// a cookie another one wrote and nobody else can read or forge it.
/// </summary>
public sealed class ExternalLoginStateProtector(IOptions<JwtOptions> jwt) : IExternalLoginStateProtector
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly Lazy<byte[]> _key = new(() => HKDF.DeriveKey(HashAlgorithmName.SHA256,
        Encoding.UTF8.GetBytes(jwt.Value.SigningKey), 32, info: Encoding.UTF8.GetBytes("staysphere/external-login-state/v1")));

    public string Protect(ExternalLoginState state)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(state);
        var output = new byte[NonceSize + TagSize + plain.Length];
        var nonce = output.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_key.Value, TagSize);
        aes.Encrypt(nonce, plain, output.AsSpan(NonceSize + TagSize), output.AsSpan(NonceSize, TagSize));
        return Base64UrlEncoder.Encode(output);
    }

    public ExternalLoginState? Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 4096) return null;
        try
        {
            var input = Base64UrlEncoder.DecodeBytes(value);
            if (input.Length <= NonceSize + TagSize) return null;
            var plain = new byte[input.Length - NonceSize - TagSize];
            using var aes = new AesGcm(_key.Value, TagSize);
            aes.Decrypt(input.AsSpan(0, NonceSize), input.AsSpan(NonceSize + TagSize), input.AsSpan(NonceSize, TagSize), plain);
            return JsonSerializer.Deserialize<ExternalLoginState>(plain);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or JsonException or ArgumentException)
        {
            return null;
        }
    }
}

public sealed class TurnstileOptions
{
    public const string Section = "Turnstile";
    public const string HttpClientName = "turnstile";
    /// <summary>Cloudflare's always-pass test secret; with it, the action check is skipped (test tokens carry no action).</summary>
    public const string TestSecret = "1x0000000000000000000000000000000AA";
    public string SiteKey { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;
    public string VerifyUrl { get; set; } = "https://challenges.cloudflare.com/turnstile/v0/siteverify";

    public bool Enabled => !string.IsNullOrWhiteSpace(SiteKey) && !string.IsNullOrWhiteSpace(SecretKey);
}

/// <summary>
/// Cloudflare Turnstile: the browser solves an invisible (or one-click) challenge and sends the token; we confirm it with
/// Cloudflare's siteverify API. Tokens are single-use and expire after 5 minutes. If Cloudflare can't be reached we let
/// the request through (rate limits and lockout still apply) rather than lock every user out, and log it.
/// </summary>
public sealed class TurnstileVerification(IHttpClientFactory http, IOptions<TurnstileOptions> options, ILogger<TurnstileVerification> logger)
    : IHumanVerification
{
    private static readonly Error Required = Error.Validation("human_check.required", "Please complete the security check and try again.");
    private static readonly Error Failed = Error.Validation("human_check.failed", "The security check failed. Please try again.");

    public string? SiteKey => options.Value.Enabled ? options.Value.SiteKey : null;

    public async Task<Result> VerifyAsync(string? token, string action, string? remoteIp, CancellationToken ct)
    {
        var o = options.Value;
        if (!o.Enabled) return Result.Success();
        if (string.IsNullOrWhiteSpace(token) || token.Length > 2048) return Required;

        TurnstileResponse? result;
        try
        {
            var form = new Dictionary<string, string> { ["secret"] = o.SecretKey, ["response"] = token };
            if (!string.IsNullOrEmpty(remoteIp)) form["remoteip"] = remoteIp;
            using var response = await http.CreateClient(TurnstileOptions.HttpClientName).PostAsync(o.VerifyUrl, new FormUrlEncodedContent(form), ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Turnstile siteverify returned {Status}; allowing the request", (int)response.StatusCode);
                return Result.Success();
            }
            result = await response.Content.ReadFromJsonAsync<TurnstileResponse>(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Turnstile siteverify unreachable; allowing the request");
            return Result.Success();
        }

        if (result is not { Success: true })
        {
            logger.LogInformation("Turnstile rejected a {Action} token: {Errors}", action, string.Join(",", result?.ErrorCodes ?? []));
            return Failed;
        }
        if (o.SecretKey != TurnstileOptions.TestSecret && !string.Equals(result.Action, action, StringComparison.Ordinal))
        {
            logger.LogWarning("Turnstile token for action {Got} used for {Expected}", result.Action, action);
            return Failed;
        }
        return Result.Success();
    }

    private sealed record TurnstileResponse(
        [property: JsonPropertyName("success")] bool Success,
        [property: JsonPropertyName("action")] string? Action,
        [property: JsonPropertyName("error-codes")] string[]? ErrorCodes);
}
