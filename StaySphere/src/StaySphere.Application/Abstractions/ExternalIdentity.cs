using StaySphere.Domain.Common;

namespace StaySphere.Application.Abstractions;

/// <summary>What a provider tells us about the person who signed in.</summary>
/// <param name="Subject">The provider's stable, unique user id (never the email, which can change or be reassigned).</param>
/// <param name="EmailVerified">
/// True only when the provider vouches that the person controls the address (Google <c>email_verified</c>, a verified
/// GitHub address). Microsoft accounts report addresses they don't verify, so that adapter always says false.
/// </param>
public sealed record ExternalIdentity(string Subject, string? Email, bool EmailVerified, string? DisplayName);

/// <summary>Parameters of one authorization-code + PKCE round trip.</summary>
public sealed record ExternalAuthorization(string State, string Nonce, string CodeChallenge, string RedirectUri);

/// <summary>An OpenID Connect / OAuth 2.0 sign-in provider (Google, Microsoft, GitHub). Registered only when configured.</summary>
public interface IExternalIdentityProvider
{
    /// <summary>Lower-case key used in URLs and stored with linked logins, e.g. "google".</summary>
    string Key { get; }
    string DisplayName { get; }
    Task<string> GetAuthorizationUrlAsync(ExternalAuthorization request, CancellationToken ct);
    /// <summary>Exchanges the code (with the PKCE verifier) and validates what comes back, including the nonce.</summary>
    Task<Result<ExternalIdentity>> RedeemAsync(string code, string codeVerifier, string nonce, string redirectUri, CancellationToken ct);
}

/// <summary>Everything the callback needs to finish a sign-in; it travels in an encrypted, short-lived cookie.</summary>
public sealed record ExternalLoginState(string Provider, string State, string CodeVerifier, string Nonce, string ReturnTo,
    Guid? LinkUserId, DateTimeOffset ExpiresAt);

/// <summary>Encrypts and authenticates <see cref="ExternalLoginState"/> so the browser can carry it but not read or change it.</summary>
public interface IExternalLoginStateProtector
{
    string Protect(ExternalLoginState state);
    ExternalLoginState? Unprotect(string? value);
}

/// <summary>Bot check on sign-up, sign-in and password reset (Cloudflare Turnstile). Off when not configured.</summary>
public interface IHumanVerification
{
    /// <summary>The public site key the browser widget needs; null when the check is off.</summary>
    string? SiteKey { get; }
    /// <param name="action">The form the token was issued for; a token from another form is refused.</param>
    Task<Result> VerifyAsync(string? token, string action, string? remoteIp, CancellationToken ct);
}
