namespace StaySphere.Contracts.Auth;

public sealed record RegisterRequest(string Email, string Password, string DisplayName);
public sealed record LoginRequest(string Email, string Password);
public sealed record VerifyEmailRequest(Guid UserId, string Token);
public sealed record ResendVerificationRequest(string Email);
public sealed record ForgotPasswordRequest(string Email);
public sealed record ResetPasswordRequest(Guid UserId, string Token, string NewPassword);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record UserDto(Guid Id, string Email, string DisplayName, string? AvatarUrl, string? Bio, string PreferredCurrency,
    bool EmailConfirmed, IReadOnlyList<string> Roles, DateTimeOffset CreatedAt, string PreferredLanguage = "en");

public sealed record AuthResponse(string AccessToken, DateTimeOffset AccessTokenExpiresAt, UserDto User);

/// <summary>Internal: the refresh token is never serialized to the body; the API writes it into an HttpOnly cookie.</summary>
public sealed record AuthResult(AuthResponse Response, string RefreshToken, DateTimeOffset RefreshTokenExpiresAt);

/// <param name="PreferredLanguage">ISO 639-1 code messages are translated into; null keeps the current one.</param>
public sealed record UpdateProfileRequest(string DisplayName, string? Bio, string PreferredCurrency, string? PreferredLanguage = null);

/// <param name="Purpose">Terms, Privacy, MarketingEmails or ProductAnalytics.</param>
public sealed record ConsentDto(string Purpose, bool Granted, bool Required, string PolicyVersion, DateTimeOffset? RecordedAt);

public sealed record UpdateConsentRequest(bool Granted);

/// <param name="Status">None, Pending, Verified or Rejected.</param>
/// <param name="Note">The host's note while pending; the admin's reason after a rejection.</param>
/// <param name="Method">Manual (admin review) or Document (automated ID check); null before any request.</param>
/// <param name="DocumentCheckAvailable">True when an identity provider is configured, so the host can verify with an ID document.</param>
public sealed record HostVerificationDto(Guid UserId, string DisplayName, string Email, string Status, string? LegalName, string? Note,
    DateTimeOffset? SubmittedAt, DateTimeOffset? VerifiedAt, string? Method = null, bool DocumentCheckAvailable = false);

public sealed record IdentityCheckDto(string Url);

public sealed record RequestHostVerificationRequest(string LegalName, string? Note);

public sealed record ReviewHostVerificationRequest(bool Approve, string? Reason);
