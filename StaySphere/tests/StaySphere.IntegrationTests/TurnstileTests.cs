using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using StaySphere.Contracts.Auth;
using StaySphere.Infrastructure.Identity;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

/// <summary>Cloudflare Turnstile on sign-up, sign-in and password reset, against a fake siteverify endpoint.</summary>
[Collection(ApiCollection.Name)]
public sealed class TurnstileTests(ApiFactory api)
{
    private const string VerifyUrl = "https://turnstile.test/siteverify";
    private const string Secret = "real-secret";
    private readonly FakeSiteVerify _cloudflare = new();

    [Fact]
    public async Task The_site_key_is_published_for_the_widget()
    {
        using var app = Start();
        var methods = await (await app.CreateClient().GetAsync("/api/v1/auth/methods")).ReadAsync<AuthMethodsDto>();
        methods.TurnstileSiteKey.ShouldBe("site-key");
    }

    [Fact]
    public async Task Sign_up_needs_a_valid_token_issued_for_the_sign_up_form()
    {
        using var app = Start();
        var client = app.CreateClient();

        var missing = await RegisterAsync(client, token: null);
        missing.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await missing.Content.ReadAsStringAsync()).ShouldContain("human_check.required");

        (await RegisterAsync(client, "forged")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await RegisterAsync(client, "valid:login")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, "a sign-in token can't be reused for sign-up");

        (await RegisterAsync(client, "valid:register")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var check = _cloudflare.Requests.Where(r => r["response"] == "valid:register").ShouldHaveSingleItem();
        check["secret"].ToString().ShouldBe(Secret);
    }

    [Fact]
    public async Task Sign_in_and_password_reset_are_checked_too()
    {
        using var app = Start();
        var client = app.CreateClient();
        var email = $"{Guid.NewGuid():N}@test.local";
        (await RegisterAsync(client, "valid:register", email)).EnsureSuccessStatusCode();

        (await Send(client, "/api/v1/auth/login", new LoginRequest(email, "Str0ngPassword!"), null)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await Send(client, "/api/v1/auth/login", new LoginRequest(email, "Str0ngPassword!"), "valid:login")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Send(client, "/api/v1/auth/forgot-password", new ForgotPasswordRequest(email), null)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await Send(client, "/api/v1/auth/forgot-password", new ForgotPasswordRequest(email), "valid:forgot_password")).StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task If_Cloudflare_is_down_people_can_still_sign_in()
    {
        using var app = Start();
        _cloudflare.Down = true;
        (await RegisterAsync(app.CreateClient(), "anything")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Without_keys_there_is_no_check()
    {
        var response = await api.CreateClient().PostAsJsonAsync("/api/v1/auth/register",
            new RegisterRequest($"{Guid.NewGuid():N}@test.local", "Str0ngPassword!", "No Check"));
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private WebApplicationFactory<Program> Start() => api.WithWebHostBuilder(b =>
    {
        b.UseSetting("Turnstile:SiteKey", "site-key");
        b.UseSetting("Turnstile:SecretKey", Secret);
        b.UseSetting("Turnstile:VerifyUrl", VerifyUrl);
        b.ConfigureTestServices(s => s.AddHttpClient(TurnstileOptions.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _cloudflare));
    });

    private static Task<HttpResponseMessage> RegisterAsync(HttpClient client, string? token, string? email = null) =>
        Send(client, "/api/v1/auth/register", new RegisterRequest(email ?? $"{Guid.NewGuid():N}@test.local", "Str0ngPassword!", "Turnstile User"), token);

    private static Task<HttpResponseMessage> Send(HttpClient client, string url, object body, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        if (token is not null) request.Headers.Add("X-Turnstile-Token", token);
        return client.SendAsync(request);
    }

    /// <summary>Tokens look like "valid:&lt;action&gt;"; anything else fails like a forged or replayed token.</summary>
    private sealed class FakeSiteVerify : HttpMessageHandler
    {
        public ConcurrentQueue<Dictionary<string, Microsoft.Extensions.Primitives.StringValues>> Requests { get; } = new();
        public bool Down { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            request.RequestUri!.ToString().ShouldBe(VerifyUrl);
            if (Down) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
            Requests.Enqueue(form);
            var token = form["response"].ToString();
            var body = token.StartsWith("valid:", StringComparison.Ordinal) && form["secret"] == Secret
                ? (object)new { success = true, action = token["valid:".Length..], hostname = "app.test" }
                : new Dictionary<string, object> { ["success"] = false, ["error-codes"] = new[] { "invalid-input-response" } };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
        }
    }
}
