using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using StaySphere.Api.Common;
using StaySphere.Application.Identity;
using StaySphere.Contracts.Auth;
using StaySphere.Domain.Common;

namespace StaySphere.Api.Controllers;

/// <summary>
/// "Continue with Google / Microsoft / GitHub". The SPA asks <c>start</c> for the provider URL (the API sets an encrypted
/// state cookie), the browser goes to the provider and comes back to <c>callback</c>, which sets the usual refresh cookie
/// and redirects to the SPA's <c>/auth/callback</c> page.
/// </summary>
[Route("api/v{version:apiVersion}/auth")]
public sealed class ExternalAuthController(IExternalLoginService external, IOptions<AppOptions> app, IWebHostEnvironment env) : ApiControllerBase
{
    public const string StateCookie = "ss_ext";
    private const string StateCookiePath = "/api/v1/auth/external";

    /// <summary>The sign-in options this server offers (provider buttons and the Turnstile site key).</summary>
    [HttpGet("methods")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AuthMethodsDto), StatusCodes.Status200OK)]
    public ActionResult<AuthMethodsDto> Methods() => Ok(external.GetMethods());

    [HttpPost("external/{provider}/start")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    [ProducesResponseType(typeof(ExternalStartResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<ExternalStartResponse>> Start(string provider, ExternalStartRequest request, CancellationToken ct) =>
        BeginAsync(provider, request.ReturnTo, link: false, ct);

    /// <summary>Connects another provider to the signed-in account.</summary>
    [HttpPost("external/{provider}/link")]
    [Authorize]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    [ProducesResponseType(typeof(ExternalStartResponse), StatusCodes.Status200OK)]
    public Task<ActionResult<ExternalStartResponse>> Link(string provider, ExternalStartRequest request, CancellationToken ct) =>
        BeginAsync(provider, request.ReturnTo, link: true, ct);

    /// <summary>The provider redirects the browser here. Always answers with a redirect into the SPA.</summary>
    [HttpGet("external/{provider}/callback")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    [ProducesResponseType(StatusCodes.Status302Found)]
    public async Task<IActionResult> Callback(string provider, [FromQuery] string? code, [FromQuery] string? state,
        [FromQuery] string? error, CancellationToken ct)
    {
        var outcome = await external.CompleteAsync(provider, code, state, error, Request.Cookies[StateCookie], ct);
        Response.Cookies.Delete(StateCookie, StateCookieOptions(DateTimeOffset.UnixEpoch));
        if (outcome.Tokens is { } tokens)
            Response.Cookies.Append(AuthController.RefreshCookie, tokens.RefreshToken, AuthController.RefreshCookieOptions(env, tokens.RefreshTokenExpiresAt));
        Response.Headers.CacheControl = "no-store";
        return Redirect(app.Value.PublicWebUrl.TrimEnd('/') + outcome.RedirectPath);
    }

    [HttpGet("external/logins")]
    [Authorize]
    [ProducesResponseType(typeof(SignInMethodsDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<SignInMethodsDto>> Logins(CancellationToken ct) => Ok(await external.GetSignInMethodsAsync(ct));

    [HttpDelete("external/logins/{provider}")]
    [Authorize]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Unlink(string provider, CancellationToken ct) => FromResult(await external.UnlinkAsync(provider, ct));

    private async Task<ActionResult<ExternalStartResponse>> BeginAsync(string provider, string? returnTo, bool link, CancellationToken ct)
    {
        // Same CSRF rule as refresh/logout: a cross-site form can't add this header, so another site can't plant its state.
        if (!Request.Headers.ContainsKey(AuthController.CsrfHeader))
            return Problem(Error.Forbidden("auth.csrf", "Missing anti-forgery header."));
        var started = await external.StartAsync(provider, returnTo, link, ct);
        if (started.IsFailure) return Problem(started.Error!);
        Response.Cookies.Append(StateCookie, started.Value.StateCookie, StateCookieOptions(started.Value.ExpiresAt));
        return Ok(new ExternalStartResponse(started.Value.AuthorizationUrl));
    }

    /// <summary>Lax, not Strict: the provider's redirect back is a cross-site top-level navigation that must carry it.</summary>
    private CookieOptions StateCookieOptions(DateTimeOffset expires) => new()
    {
        HttpOnly = true,
        Secure = !env.IsEnvironment("Testing"),
        SameSite = SameSiteMode.Lax,
        Path = StateCookiePath,
        Expires = expires,
        IsEssential = true,
    };
}
