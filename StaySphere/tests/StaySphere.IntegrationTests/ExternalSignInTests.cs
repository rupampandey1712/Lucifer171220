using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StaySphere.Contracts.Auth;
using StaySphere.Infrastructure.Identity;
using StaySphere.Infrastructure.Persistence;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

/// <summary>"Continue with Google / Microsoft / GitHub" against an in-process fake of each provider.</summary>
[Collection(ApiCollection.Name)]
public sealed class ExternalSignInTests(ApiFactory api)
{
    private const string AppUrl = "https://app.test";
    private readonly FakeIdentityProvider _idp = new();

    [Fact]
    public async Task Google_sign_in_creates_a_confirmed_account_and_later_signs_in_to_the_same_one()
    {
        using var app = Start();
        var email = NewEmail();

        var (client, callback) = await SignInAsync(app, "google", "g-" + Guid.NewGuid(), email, name: "Gita Gmail", returnTo: "/trips");

        callback.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        callback.Headers.Location!.ToString().ShouldBe($"{AppUrl}/auth/callback?returnTo=%2Ftrips");
        callback.Headers.GetValues("Set-Cookie").ShouldContain(c => c.StartsWith("ss_rt=") && c.Contains("httponly") && c.Contains("samesite=strict"));
        var session = await RefreshAsync(client);
        session.User.Email.ShouldBe(email);
        session.User.DisplayName.ShouldBe("Gita Gmail");
        session.User.EmailConfirmed.ShouldBeTrue("Google vouched for the address");

        var methods = await (await Authed(app, session).GetAsync("/api/v1/auth/external/logins")).ReadAsync<SignInMethodsDto>();
        methods.HasPassword.ShouldBeFalse();
        methods.Linked.ShouldHaveSingleItem().Provider.ShouldBe("google");

        // Same Google account, new browser → same StaySphere account.
        var subject = await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().ExternalLogins
            .Where(l => l.UserId == session.User.Id).Select(l => l.Subject).SingleAsync());
        var (again, _) = await SignInAsync(app, "google", subject, email);
        (await RefreshAsync(again)).User.Id.ShouldBe(session.User.Id);
    }

    [Fact]
    public async Task The_state_cookie_is_encrypted_short_lived_and_scoped_to_the_callback()
    {
        using var app = Start();
        var client = NewClient(app);
        var start = await StartAsync(client, "google", "/trips");

        var cookie = start.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("ss_ext="));
        cookie.ShouldContain("httponly");
        cookie.ShouldContain("samesite=lax");
        cookie.ShouldContain("path=/api/v1/auth/external");
        cookie.ShouldNotContain("trips", Case.Insensitive, "the cookie's contents are encrypted");
        var url = (await start.ReadAsync<ExternalStartResponse>()).Url;
        url.ShouldStartWith(FakeIdentityProvider.GoogleAuthority + "/authorize?");
        var query = QueryHelpers.ParseQuery(new Uri(url).Query);
        query["redirect_uri"].ToString().ShouldBe($"{AppUrl}/api/v1/auth/external/google/callback");
        query["code_challenge_method"].ToString().ShouldBe("S256");
        query["state"].ToString().Length.ShouldBeGreaterThan(30);
    }

    [Fact]
    public async Task A_sign_in_the_browser_did_not_start_is_refused()
    {
        using var app = Start();
        // The attacker starts a sign-in with their own Google account and stops before the callback…
        var attacker = NewClient(app);
        var start = await (await StartAsync(attacker, "google", "/")).ReadAsync<ExternalStartResponse>();
        var code = _idp.Approve("google", start.Url, "attacker-" + Guid.NewGuid(), NewEmail());
        var state = QueryHelpers.ParseQuery(new Uri(start.Url).Query)["state"].ToString();
        var trap = $"/api/v1/auth/external/google/callback?code={code}&state={Uri.EscapeDataString(state)}";

        // …then lures the victim to the callback link (login CSRF). Without the attacker's cookie, it fails.
        var victim = NewClient(app);
        var response = await victim.GetAsync(trap);
        response.Headers.Location!.ToString().ShouldContain("error=state");
        response.Headers.TryGetValues("Set-Cookie", out var cookies).ShouldBeTrue();
        cookies!.ShouldNotContain(c => c.StartsWith("ss_rt=") && !c.Contains("expires=Thu, 01 Jan 1970"));

        // A victim with their own sign-in in progress is protected too: the states don't match.
        var victim2 = NewClient(app);
        await StartAsync(victim2, "google", "/");
        (await victim2.GetAsync(trap)).Headers.Location!.ToString().ShouldContain("error=state");

        // A forged cookie doesn't decrypt.
        var forger = NewClient(app);
        forger.DefaultRequestHeaders.Add("Cookie", "ss_ext=" + new string('A', 120));
        (await forger.GetAsync(trap)).Headers.Location!.ToString().ShouldContain("error=state");
    }

    [Theory]
    [InlineData(IdTokenTamper.WrongNonce)]
    [InlineData(IdTokenTamper.WrongAudience)]
    [InlineData(IdTokenTamper.SignedByAnotherKey)]
    [InlineData(IdTokenTamper.Expired)]
    [InlineData(IdTokenTamper.WrongIssuer)]
    public async Task Id_tokens_that_fail_validation_are_refused(IdTokenTamper tamper)
    {
        using var app = Start();
        var email = NewEmail();

        var (_, callback) = await SignInAsync(app, "google", "g-" + Guid.NewGuid(), email, tamper: tamper);

        callback.Headers.Location!.ToString().ShouldContain("error=failed");
        (await UserExistsAsync(email)).ShouldBeFalse();
    }

    [Fact]
    public async Task A_verified_email_joins_the_existing_account_and_keeps_its_password()
    {
        using var app = Start();
        var (_, registered) = await api.RegisterAsync();
        await ConfirmEmailAsync(registered.User.Id);

        var (client, _) = await SignInAsync(app, "google", "g-" + Guid.NewGuid(), registered.User.Email);

        (await RefreshAsync(client)).User.Id.ShouldBe(registered.User.Id);
        (await api.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(registered.User.Email, "Str0ngPassword!")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_unconfirmed_account_is_claimed_by_the_real_owner_and_the_squatters_password_stops_working()
    {
        using var app = Start();
        // Someone registered the victim's address first, without ever confirming it, and stays signed in.
        var squatter = api.CreateClient();
        var email = NewEmail();
        var register = await squatter.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "Squatter#Pass1", "Not Me"));
        var squatterId = (await register.ReadAsync<AuthResponse>()).User.Id;
        var squatterCookie = register.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("ss_rt=")).Split(';')[0];

        var (owner, _) = await SignInAsync(app, "google", "g-" + Guid.NewGuid(), email);

        var session = await RefreshAsync(owner);
        session.User.Id.ShouldBe(squatterId);
        session.User.EmailConfirmed.ShouldBeTrue();
        (await api.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, "Squatter#Pass1")))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized, "the squatter's password was discarded");
        var refresh = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        refresh.Headers.Add("Cookie", squatterCookie);
        refresh.Headers.Add("X-Requested-With", "XMLHttpRequest");
        (await api.CreateClient().SendAsync(refresh)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized, "the squatter's session was ended");
    }

    [Fact]
    public async Task A_Microsoft_email_never_joins_an_existing_account_and_new_accounts_must_confirm_it()
    {
        using var app = Start();
        var (_, registered) = await api.RegisterAsync();
        await ConfirmEmailAsync(registered.User.Id);

        // Microsoft doesn't verify the email claim (a tenant admin can set any address), so this would be a takeover.
        var (_, refused) = await SignInAsync(app, "microsoft", "ms-" + Guid.NewGuid(), registered.User.Email);
        refused.Headers.Location!.ToString().ShouldContain("error=account_exists");
        (await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().ExternalLogins.AnyAsync(l => l.UserId == registered.User.Id)))
            .ShouldBeFalse();

        var email = NewEmail();
        var (client, _) = await SignInAsync(app, "microsoft", "ms-" + Guid.NewGuid(), email, name: "Mia Microsoft");
        var session = await RefreshAsync(client);
        session.User.Email.ShouldBe(email);
        session.User.EmailConfirmed.ShouldBeFalse("a verification email is sent instead");
    }

    [Fact]
    public async Task GitHub_uses_only_a_verified_address()
    {
        using var app = Start();
        var verified = NewEmail();
        var (client, _) = await SignInAsync(app, "github", "4242" + Random.Shared.Next(100_000), null, name: "Octo Cat", gitHubEmails:
        [
            new("unverified-primary@test.local", Primary: true, Verified: false),
            new(verified, Primary: false, Verified: true),
        ]);
        var session = await RefreshAsync(client);
        session.User.Email.ShouldBe(verified);
        session.User.EmailConfirmed.ShouldBeTrue();

        var (_, noEmail) = await SignInAsync(app, "github", "5151" + Random.Shared.Next(100_000), null,
            gitHubEmails: [new("nope@test.local", Primary: true, Verified: false)]);
        noEmail.Headers.Location!.ToString().ShouldContain("error=no_email");
    }

    [Fact]
    public async Task Signed_in_users_can_connect_and_disconnect_providers_but_not_lock_themselves_out()
    {
        using var app = Start();
        var (_, user) = await api.RegisterAsync();
        var client = Authed(app, user, NewClient(app));

        var link = await client.SendAsync(Post($"/api/v1/auth/external/github/link", new ExternalStartRequest("/account")));
        link.StatusCode.ShouldBe(HttpStatusCode.OK);
        var linkUrl = (await link.ReadAsync<ExternalStartResponse>()).Url;
        var subject = "77" + Random.Shared.Next(100_000);
        var code = _idp.Approve("github", linkUrl, subject, null, gitHubEmails: [new(NewEmail(), true, true)]);
        var callback = await client.GetAsync($"/api/v1/auth/external/github/callback?code={code}&state={StateOf(linkUrl)}");
        callback.Headers.Location!.ToString().ShouldBe($"{AppUrl}/auth/callback?returnTo=%2Faccount&linked=github");
        callback.Headers.TryGetValues("Set-Cookie", out var set);
        (set ?? []).ShouldNotContain(c => c.StartsWith("ss_rt=") && !c.Contains("1970"), "linking doesn't start another session");

        var methods = await (await client.GetAsync("/api/v1/auth/external/logins")).ReadAsync<SignInMethodsDto>();
        methods.Linked.ShouldHaveSingleItem().Provider.ShouldBe("github");
        methods.Available.Select(p => p.Key).ShouldBe(["google", "microsoft"], ignoreOrder: true);

        // Signing in with that GitHub account now opens this account, even though its emails differ.
        var (gitHub, _) = await SignInAsync(app, "github", subject, null, gitHubEmails: [new(NewEmail(), true, true)]);
        (await RefreshAsync(gitHub)).User.Id.ShouldBe(user.User.Id);

        // Another user can't take over that GitHub identity.
        var (_, other) = await api.RegisterAsync();
        var otherClient = Authed(app, other, NewClient(app));
        var steal = await (await otherClient.SendAsync(Post("/api/v1/auth/external/github/link", new ExternalStartRequest("/account")))).ReadAsync<ExternalStartResponse>();
        var stolen = _idp.Approve("github", steal.Url, subject, null, gitHubEmails: [new(NewEmail(), true, true)]);
        (await otherClient.GetAsync($"/api/v1/auth/external/github/callback?code={stolen}&state={StateOf(steal.Url)}"))
            .Headers.Location!.ToString().ShouldContain("error=already_linked");

        (await client.DeleteAsync("/api/v1/auth/external/logins/github")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // A Google-only account can't remove its only way in.
        var (googleOnly, _) = await SignInAsync(app, "google", "g-" + Guid.NewGuid(), NewEmail());
        var googleSession = await RefreshAsync(googleOnly);
        var unlink = await Authed(app, googleSession).DeleteAsync("/api/v1/auth/external/logins/google");
        unlink.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Suspended_accounts_cannot_sign_in_with_a_provider()
    {
        using var app = Start();
        var subject = "g-" + Guid.NewGuid();
        var (client, _) = await SignInAsync(app, "google", subject, NewEmail());
        var session = await RefreshAsync(client);
        await api.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            (await db.Users.SingleAsync(u => u.Id == session.User.Id)).Suspend();
            await db.SaveChangesAsync();
        });

        var (_, callback) = await SignInAsync(app, "google", subject, session.User.Email);
        callback.Headers.Location!.ToString().ShouldContain("error=suspended");
    }

    [Theory]
    [InlineData("//evil.example/phish")]
    [InlineData("https://evil.example")]
    [InlineData("/\\evil.example")]
    public async Task After_signing_in_the_browser_stays_on_the_site(string returnTo)
    {
        using var app = Start();
        var (_, callback) = await SignInAsync(app, "google", "g-" + Guid.NewGuid(), NewEmail(), returnTo: returnTo);
        callback.Headers.Location!.ToString().ShouldBe($"{AppUrl}/auth/callback?returnTo=%2F");
    }

    [Fact]
    public async Task Only_configured_providers_are_offered_and_starting_needs_the_anti_forgery_header()
    {
        using var app = Start();
        var methods = await (await app.CreateClient().GetAsync("/api/v1/auth/methods")).ReadAsync<AuthMethodsDto>();
        methods.Providers.Select(p => p.Key).ShouldBe(["google", "microsoft", "github"], ignoreOrder: true);
        methods.TurnstileSiteKey.ShouldBeNull();

        (await NewClient(app).SendAsync(Post("/api/v1/auth/external/facebook/start", new ExternalStartRequest("/")))).StatusCode
            .ShouldBe(HttpStatusCode.NotFound);
        (await NewClient(app).PostAsJsonAsync("/api/v1/auth/external/google/start", new ExternalStartRequest("/"))).StatusCode
            .ShouldBe(HttpStatusCode.Forbidden);

        // The default test host has no providers configured.
        (await (await api.CreateClient().GetAsync("/api/v1/auth/methods")).ReadAsync<AuthMethodsDto>()).Providers.ShouldBeEmpty();
    }

    private WebApplicationFactory<Program> Start() => api.WithWebHostBuilder(b =>
    {
        b.UseSetting("App:PublicWebUrl", AppUrl);
        foreach (var provider in new[] { "Google", "Microsoft", "GitHub" })
        {
            b.UseSetting($"Auth:External:{provider}:ClientId", FakeIdentityProvider.ClientIdFor(provider.ToLowerInvariant()));
            b.UseSetting($"Auth:External:{provider}:ClientSecret", FakeIdentityProvider.ClientSecret);
        }
        b.UseSetting("Auth:External:Google:Authority", FakeIdentityProvider.GoogleAuthority);
        b.UseSetting("Auth:External:Microsoft:Authority", FakeIdentityProvider.MicrosoftAuthority);
        b.UseSetting("Auth:External:GitHub:AuthorizeUrl", FakeIdentityProvider.GitHubBase + "/login/oauth/authorize");
        b.UseSetting("Auth:External:GitHub:TokenUrl", FakeIdentityProvider.GitHubBase + "/login/oauth/access_token");
        b.UseSetting("Auth:External:GitHub:ApiBaseUrl", FakeIdentityProvider.GitHubBase + "/api");
        b.ConfigureTestServices(s => s.AddHttpClient(ExternalAuthOptions.HttpClientName).ConfigurePrimaryHttpMessageHandler(_idp.CreateHandler));
    });

    private async Task<(HttpClient Client, HttpResponseMessage Callback)> SignInAsync(WebApplicationFactory<Program> app, string provider,
        string subject, string? email, string? name = null, string returnTo = "/", IdTokenTamper tamper = IdTokenTamper.None,
        IReadOnlyList<FakeIdentityProvider.GitHubEmail>? gitHubEmails = null)
    {
        var client = NewClient(app);
        var start = await StartAsync(client, provider, returnTo);
        start.StatusCode.ShouldBe(HttpStatusCode.OK);
        var url = (await start.ReadAsync<ExternalStartResponse>()).Url;
        var code = _idp.Approve(provider, url, subject, email, name: name, tamper: tamper, gitHubEmails: gitHubEmails);
        var callback = await client.GetAsync($"/api/v1/auth/external/{provider}/callback?code={code}&state={StateOf(url)}");
        callback.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return (client, callback);
    }

    private static Task<HttpResponseMessage> StartAsync(HttpClient client, string provider, string returnTo) =>
        client.SendAsync(Post($"/api/v1/auth/external/{provider}/start", new ExternalStartRequest(returnTo)));

    private static HttpRequestMessage Post(string url, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        return request;
    }

    private static async Task<AuthResponse> RefreshAsync(HttpClient client)
    {
        var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh") { Headers = { { "X-Requested-With", "XMLHttpRequest" } } });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.ReadAsync<AuthResponse>();
    }

    private static HttpClient NewClient(WebApplicationFactory<Program> app) =>
        app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    private static HttpClient Authed(WebApplicationFactory<Program> app, AuthResponse session, HttpClient? client = null)
    {
        client ??= NewClient(app);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        return client;
    }

    private static string StateOf(string url) => Uri.EscapeDataString(QueryHelpers.ParseQuery(new Uri(url).Query)["state"].ToString());

    private static string NewEmail() => $"{Guid.NewGuid():N}@test.local";

    private Task<bool> UserExistsAsync(string email) =>
        api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Users.AnyAsync(u => u.Email == email));

    private Task ConfirmEmailAsync(Guid userId) => api.WithScopeAsync(async sp =>
    {
        var db = sp.GetRequiredService<AppDbContext>();
        (await db.Users.SingleAsync(u => u.Id == userId)).ConfirmEmail();
        await db.SaveChangesAsync();
    });
}
