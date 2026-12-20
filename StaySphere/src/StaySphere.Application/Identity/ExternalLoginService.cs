using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Common;
using StaySphere.Contracts.Auth;
using StaySphere.Domain.Common;
using StaySphere.Domain.Identity;
using StaySphere.Domain.ValueObjects;

namespace StaySphere.Application.Identity;

/// <summary>Where the browser goes after the provider sends it back, and the session to start (null when only linking).</summary>
public sealed record ExternalLoginOutcome(string RedirectPath, AuthResult? Tokens);

/// <summary>A started sign-in: the provider URL to open and the encrypted state the API stores in a cookie.</summary>
public sealed record ExternalLoginStart(string AuthorizationUrl, string StateCookie, DateTimeOffset ExpiresAt);

public interface IExternalLoginService
{
    AuthMethodsDto GetMethods();
    Task<Result<ExternalLoginStart>> StartAsync(string provider, string? returnTo, bool link, CancellationToken ct);
    /// <summary>Never fails outright: errors become a redirect that shows the reason, because the browser is mid-navigation.</summary>
    Task<ExternalLoginOutcome> CompleteAsync(string provider, string? code, string? state, string? providerError, string? stateCookie, CancellationToken ct);
    Task<SignInMethodsDto> GetSignInMethodsAsync(CancellationToken ct);
    Task<Result> UnlinkAsync(string provider, CancellationToken ct);
}

/// <summary>
/// "Continue with Google / Microsoft / GitHub": OAuth 2.0 authorization code flow with PKCE, a nonce for OpenID
/// Connect providers, and state bound to the browser by an encrypted cookie (so nobody can complete a sign-in that their
/// victim's browser didn't start — login CSRF).
/// </summary>
/// <remarks>
/// Account rules:
/// <list type="bullet">
/// <item>A known provider identity signs in to the account it is linked to.</item>
/// <item>A new identity whose email the provider has verified joins the account with that email. If that account
/// never confirmed its email, its password is discarded first: whoever registered it may not own the address.</item>
/// <item>A new identity with an unverified email may only create a new account (which must then confirm the email);
/// it never joins an existing one. The user links it from their account page instead.</item>
/// </list>
/// </remarks>
public sealed class ExternalLoginService(
    IAppDbContext db,
    IEnumerable<IExternalIdentityProvider> providers,
    IExternalLoginStateProtector protector,
    IHumanVerification humanVerification,
    IAuthService auth,
    IPasswordHasher hasher,
    IAuditLogger audit,
    ICurrentUser currentUser,
    TimeProvider clock,
    IOptions<AppOptions> options,
    ILogger<ExternalLoginService> logger) : IExternalLoginService
{
    public static readonly TimeSpan StateLifetime = TimeSpan.FromMinutes(10);
    public const string CallbackPage = "/auth/callback";

    private readonly Dictionary<string, IExternalIdentityProvider> _providers =
        providers.ToDictionary(p => p.Key, StringComparer.OrdinalIgnoreCase);

    public AuthMethodsDto GetMethods() => new(Available(), humanVerification.SiteKey);

    public async Task<Result<ExternalLoginStart>> StartAsync(string provider, string? returnTo, bool link, CancellationToken ct)
    {
        if (!_providers.TryGetValue(provider, out var idp))
            return Error.NotFound("external.unknown_provider", "This sign-in option is not available.");
        Guid? linkUserId = link ? currentUser.RequireUserId() : null;

        var verifier = TokenHasher.GenerateToken(48);
        var state = new ExternalLoginState(idp.Key, TokenHasher.GenerateToken(), verifier, TokenHasher.GenerateToken(),
            SafeReturnTo(returnTo), linkUserId, clock.GetUtcNow().Add(StateLifetime));
        var url = await idp.GetAuthorizationUrlAsync(
            new ExternalAuthorization(state.State, state.Nonce, CodeChallenge(verifier), RedirectUri(idp.Key)), ct);
        return new ExternalLoginStart(url, protector.Protect(state), state.ExpiresAt);
    }

    public async Task<ExternalLoginOutcome> CompleteAsync(string provider, string? code, string? state, string? providerError,
        string? stateCookie, CancellationToken ct)
    {
        var saved = protector.Unprotect(stateCookie);
        var returnTo = saved?.ReturnTo ?? "/";
        if (!_providers.TryGetValue(provider, out var idp)) return Fail("unknown_provider", returnTo);
        if (!string.IsNullOrEmpty(providerError)) return Fail("cancelled", returnTo);
        if (saved is null || !string.Equals(saved.Provider, idp.Key, StringComparison.Ordinal)
            || saved.ExpiresAt <= clock.GetUtcNow() || string.IsNullOrEmpty(state) || !FixedTimeEquals(saved.State, state))
        {
            logger.LogWarning("External sign-in with {Provider} rejected: state missing, expired or mismatched", idp.Key);
            return Fail("state", returnTo);
        }
        if (string.IsNullOrEmpty(code)) return Fail("failed", returnTo);

        var redeemed = await idp.RedeemAsync(code, saved.CodeVerifier, saved.Nonce, RedirectUri(idp.Key), ct);
        if (redeemed.IsFailure)
        {
            logger.LogWarning("External sign-in with {Provider} failed: {Error}", idp.Key, redeemed.Error!.Code);
            return Fail("failed", returnTo);
        }
        var identity = redeemed.Value;
        if (string.IsNullOrWhiteSpace(identity.Subject) || identity.Subject.Length > ExternalLogin.MaxSubjectLength)
            return Fail("failed", returnTo);

        try
        {
            return saved.LinkUserId is { } userId
                ? await LinkAsync(userId, idp, identity, returnTo, ct)
                : await SignInAsync(idp, identity, returnTo, ct);
        }
        catch (DbUpdateException ex) when (db.IsUniqueViolation(ex))
        {
            // Two callbacks for the same identity raced (double click, two tabs); the other one linked it.
            return Fail("try_again", returnTo);
        }
    }

    public async Task<SignInMethodsDto> GetSignInMethodsAsync(CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var hasPassword = await db.Users.Where(u => u.Id == userId).Select(u => u.HasPassword).FirstAsync(ct);
        var logins = await db.ExternalLogins.AsNoTracking().Where(l => l.UserId == userId).OrderBy(l => l.CreatedAt).ToListAsync(ct);
        var linked = logins.Select(l => new LinkedLoginDto(l.Provider, NameOf(l.Provider), l.Email, l.CreatedAt, l.LastUsedAt)).ToList();
        var available = Available().Where(p => logins.All(l => l.Provider != p.Key)).ToList();
        return new SignInMethodsDto(hasPassword, linked, available);
    }

    public async Task<Result> UnlinkAsync(string provider, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var key = provider.ToLowerInvariant();
        var logins = await db.ExternalLogins.Where(l => l.UserId == userId).ToListAsync(ct);
        var login = logins.FirstOrDefault(l => l.Provider == key);
        if (login is null) return Error.NotFound("external.not_linked", "That sign-in method is not connected.");
        var hasPassword = await db.Users.Where(u => u.Id == userId).Select(u => u.HasPassword).FirstAsync(ct);
        if (!hasPassword && logins.Count == 1)
            return Error.Conflict("external.last_method",
                "This is your only way to sign in. Set a password (use \"Forgot password\") or connect another account first.");
        db.ExternalLogins.Remove(login);
        audit.Record("auth.external_unlinked", nameof(User), userId.ToString(), new { provider = key });
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    private async Task<ExternalLoginOutcome> LinkAsync(Guid userId, IExternalIdentityProvider idp, ExternalIdentity identity,
        string returnTo, CancellationToken ct)
    {
        var existing = await db.ExternalLogins.FirstOrDefaultAsync(l => l.Provider == idp.Key && l.Subject == identity.Subject, ct);
        if (existing is not null && existing.UserId != userId) return Fail("already_linked", returnTo);
        if (await db.ExternalLogins.AnyAsync(l => l.UserId == userId && l.Provider == idp.Key && l.Subject != identity.Subject, ct))
            return Fail("provider_taken", returnTo);
        if (!await db.Users.AnyAsync(u => u.Id == userId && u.Status == UserStatus.Active, ct)) return Fail("suspended", returnTo);

        if (existing is null)
        {
            db.ExternalLogins.Add(ExternalLogin.Link(userId, idp.Key, identity.Subject, identity.Email, clock.GetUtcNow()));
            audit.Record("auth.external_linked", nameof(User), userId.ToString(), new { provider = idp.Key });
            await db.SaveChangesAsync(ct);
        }
        return new ExternalLoginOutcome(Redirect(returnTo, ("linked", idp.Key)), null);
    }

    private async Task<ExternalLoginOutcome> SignInAsync(IExternalIdentityProvider idp, ExternalIdentity identity, string returnTo,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var login = await db.ExternalLogins.FirstOrDefaultAsync(l => l.Provider == idp.Key && l.Subject == identity.Subject, ct);
        User? user;
        if (login is not null)
        {
            user = await db.Users.Include(u => u.Roles).FirstAsync(u => u.Id == login.UserId, ct);
            if (user.Status != UserStatus.Active) return Fail("suspended", returnTo);
            login.RecordUse(now);
        }
        else
        {
            var email = EmailAddress.Create(identity.Email);
            if (email.IsFailure) return Fail("no_email", returnTo);
            user = await db.Users.Include(u => u.Roles).FirstOrDefaultAsync(u => u.NormalizedEmail == email.Value.Normalized, ct);
            if (user is not null)
            {
                if (!identity.EmailVerified) return Fail("account_exists", returnTo);
                if (user.Status != UserStatus.Active) return Fail("suspended", returnTo);
                if (await db.ExternalLogins.AnyAsync(l => l.UserId == user.Id && l.Provider == idp.Key, ct))
                    return Fail("provider_taken", returnTo); // another account at this provider already uses this email's account
                if (!user.EmailConfirmed)
                {
                    user.ClaimUnconfirmedEmail(UnusablePasswordHash());
                    await db.RefreshTokens.Where(t => t.UserId == user.Id && t.RevokedAt == null).ForEachAsync(t => t.Revoke(now), ct);
                    audit.Record("auth.unconfirmed_account_claimed", nameof(User), user.Id.ToString(), new { provider = idp.Key }, actorOverride: user.Id);
                }
            }
            else
            {
                user = User.RegisterExternal(email.Value, DisplayNameFor(identity, email.Value), UnusablePasswordHash(), identity.EmailVerified, now);
                db.Users.Add(user);
                db.ConsentRecords.Add(ConsentRecord.Record(user.Id, ConsentPurpose.Terms, true, currentUser.IpAddress, now));
                db.ConsentRecords.Add(ConsentRecord.Record(user.Id, ConsentPurpose.Privacy, true, currentUser.IpAddress, now));
                audit.Record("user.registered", nameof(User), user.Id.ToString(), new { provider = idp.Key }, actorOverride: user.Id);
            }
            db.ExternalLogins.Add(ExternalLogin.Link(user.Id, idp.Key, identity.Subject, identity.Email, now));
            audit.Record("auth.external_linked", nameof(User), user.Id.ToString(), new { provider = idp.Key }, actorOverride: user.Id);
        }

        user.RecordSuccessfulLogin(now);
        audit.Record("auth.login", nameof(User), user.Id.ToString(), new { provider = idp.Key }, actorOverride: user.Id);
        await db.SaveChangesAsync(ct);
        if (!user.EmailConfirmed) await auth.ResendVerificationAsync(user.Email, ct);

        var tokens = await auth.IssueForUserAsync(user, ct);
        return new ExternalLoginOutcome(Redirect(returnTo), tokens.Value);
    }

    private List<ExternalProviderDto> Available() => [.. _providers.Values.Select(p => new ExternalProviderDto(p.Key, p.DisplayName))];

    private string NameOf(string key) => _providers.TryGetValue(key, out var p) ? p.DisplayName : key;

    private string RedirectUri(string key) => $"{options.Value.PublicWebUrl.TrimEnd('/')}/api/v1/auth/external/{key}/callback";

    private string UnusablePasswordHash() => hasher.Hash(TokenHasher.GenerateToken(32));

    private static ExternalLoginOutcome Fail(string reason, string returnTo) => new(Redirect(returnTo, ("error", reason)), null);

    private static string Redirect(string returnTo, params (string Key, string Value)[] extra)
    {
        var query = new StringBuilder($"{CallbackPage}?returnTo={Uri.EscapeDataString(returnTo)}");
        foreach (var (key, value) in extra) query.Append('&').Append(key).Append('=').Append(Uri.EscapeDataString(value));
        return query.ToString();
    }

    /// <summary>Same rule as the SPA: only in-app paths, so a sign-in link can't send the user to another site.</summary>
    public static string SafeReturnTo(string? value) =>
        value is { Length: > 0 and <= 500 } && value[0] == '/' && !value.StartsWith("//", StringComparison.Ordinal)
        && !value.Contains('\\') && !value.Any(char.IsControl)
            ? value
            : "/";

    private static string CodeChallenge(string verifier) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool FixedTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static string DisplayNameFor(ExternalIdentity identity, EmailAddress email)
    {
        var name = string.IsNullOrWhiteSpace(identity.DisplayName) ? email.Value[..email.Value.IndexOf('@')] : identity.DisplayName.Trim();
        return name.Length > 80 ? name[..80] : name;
    }
}
