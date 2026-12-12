using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using StaySphere.Contracts;
using StaySphere.Contracts.Auth;
using StaySphere.Contracts.Properties;
using StaySphere.Infrastructure.Persistence;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

/// <summary>
/// Known web attacks thrown at the real API (SQL Server underneath): injection, stored XSS payloads, forged and tampered
/// tokens, mass assignment, path traversal and error disclosure. CSRF on the refresh cookie, IDOR and rate limits have
/// their own tests (AuthTests, AuthorizationTests, the per-feature suites).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class WebSecurityTests(ApiFactory api)
{
    private const string SigningKey = "integration-tests-signing-key-0123456789abcdef";

    public static TheoryData<string> SqlPayloads => new()
    {
        "' OR '1'='1",
        "'; DROP TABLE [catalog].[Properties]; --",
        "x' UNION SELECT Email, PasswordHash FROM [identity].[Users] --",
        "%' AND 1=CONVERT(int, @@version) --",
        "\\'; WAITFOR DELAY '0:0:5' --",
    };

    [Theory]
    [MemberData(nameof(SqlPayloads))]
    public async Task Search_treats_sql_injection_as_plain_text(string payload)
    {
        var (_, host) = await api.RegisterHostAsync();
        await api.CreatePublishedPropertyAsync(host.User.Id);
        var client = api.CreateClient();
        var started = DateTime.UtcNow;

        var search = await client.GetAsync($"/api/v1/search/properties?location={Uri.EscapeDataString(payload)}");
        var suggest = await client.GetAsync($"/api/v1/search/suggest?q={Uri.EscapeDataString(payload)}");

        search.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await search.ReadAsync<PagedResult<PropertyCardDto>>()).TotalCount.ShouldBe(0, "the payload is a location nobody lives in, not a condition");
        suggest.StatusCode.ShouldBe(HttpStatusCode.OK);
        (DateTime.UtcNow - started).ShouldBeLessThan(TimeSpan.FromSeconds(5), "WAITFOR must not run");
        (await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Properties.AnyAsync())).ShouldBeTrue("nothing was dropped");
    }

    [Theory]
    [MemberData(nameof(SqlPayloads))]
    public async Task Login_with_sql_injection_fails_like_any_wrong_password(string payload)
    {
        var response = await api.CreateClient().PostJsonAsync("/api/v1/auth/login", new LoginRequest($"admin@example.local{payload}", payload));
        response.StatusCode.ShouldBeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Stored_script_payloads_come_back_as_inert_json_text()
    {
        const string payload = "<script>alert(document.cookie)</script><img src=x onerror=alert(1)><a href=\"javascript:alert(1)\">x</a>";
        var (_, host) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(host.User.Id);
        var (guest, _) = await api.RegisterAsync();

        var start = await guest.PostJsonAsync("/api/v1/conversations", new { propertyId, reservationId = (Guid?)null, message = payload });
        start.StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.Created);
        var conversationId = (await start.ReadAsync<JsonElement>()).GetProperty("id").GetGuid();
        var messages = await guest.GetAsync($"/api/v1/conversations/{conversationId}/messages");

        messages.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");
        messages.Headers.GetValues("X-Content-Type-Options").ShouldContain("nosniff");
        messages.Headers.GetValues("Content-Security-Policy").Single().ShouldContain("default-src 'none'");
        // Stored exactly as typed and served as JSON data (never HTML); the SPA renders it as text, which React escapes.
        var stored = (await messages.ReadAsync<JsonElement>()).GetProperty("items").EnumerateArray().Select(m => m.GetProperty("body").GetString());
        stored.ShouldContain(payload);
    }

    [Fact]
    public async Task Unsigned_tokens_are_rejected()
    {
        var (_, auth) = await api.RegisterAsync();
        static string B64(string s) => Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(s));
        var exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();
        var none = $"{B64("{\"alg\":\"none\",\"typ\":\"JWT\"}")}.{B64($$"""{"sub":"{{auth.User.Id}}","iss":"staysphere","aud":"staysphere-web","exp":{{exp}},"http://schemas.microsoft.com/ws/2008/06/identity/claims/role":"Admin"}""")}.";

        (await WithToken(none).GetAsync("/api/v1/me")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Tokens_signed_with_another_key_or_edited_after_signing_are_rejected()
    {
        var (_, auth) = await api.RegisterAsync();
        var stamp = await SecurityStampAsync(auth.User.Id);
        var forged = Token(auth.User.Id, stamp, "attacker-key-attacker-key-attacker-key-0123", DateTime.UtcNow.AddHours(1), admin: true);
        (await WithToken(forged).GetAsync("/api/v1/admin/fraud-alerts")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // Keep the real signature, swap in a payload that claims the Admin role.
        var parts = auth.AccessToken.Split('.');
        var payload = JsonSerializer.Deserialize<Dictionary<string, object>>(Base64UrlEncoder.Decode(parts[1]))!;
        payload["http://schemas.microsoft.com/ws/2008/06/identity/claims/role"] = "Admin";
        var tampered = $"{parts[0]}.{Base64UrlEncoder.Encode(JsonSerializer.Serialize(payload))}.{parts[2]}";
        (await WithToken(tampered).GetAsync("/api/v1/admin/fraud-alerts")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Expired_tokens_and_tokens_from_before_a_password_change_are_rejected()
    {
        var (_, auth) = await api.RegisterAsync();
        var stamp = await SecurityStampAsync(auth.User.Id);
        var valid = Token(auth.User.Id, stamp, SigningKey, DateTime.UtcNow.AddMinutes(10));
        (await WithToken(valid).GetAsync("/api/v1/me")).StatusCode.ShouldBe(HttpStatusCode.OK, "control: a correctly made token works");

        var expired = Token(auth.User.Id, stamp, SigningKey, DateTime.UtcNow.AddMinutes(-10));
        (await WithToken(expired).GetAsync("/api/v1/me")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var staleStamp = Token(auth.User.Id, "an-old-security-stamp", SigningKey, DateTime.UtcNow.AddMinutes(10));
        (await WithToken(staleStamp).GetAsync("/api/v1/me")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Sign_up_ignores_extra_fields_that_try_to_grant_roles()
    {
        var email = $"{Guid.NewGuid():N}@test.local";
        var response = await api.CreateClient().PostJsonAsync("/api/v1/auth/register",
            new { email, password = "Str0ngPassword!", displayName = "Mallory", roles = new[] { "Admin" }, isAdmin = true, emailConfirmed = true });
        response.EnsureSuccessStatusCode();

        var auth = await response.ReadAsync<AuthResponse>();
        auth.User.Roles.ShouldNotContain("Admin");
        (await WithToken(auth.AccessToken).GetAsync("/api/v1/admin/fraud-alerts")).StatusCode
            .ShouldBe(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("/media/..%2f..%2fappsettings.json")]
    [InlineData("/media/%2e%2e/%2e%2e/appsettings.json")]
    [InlineData("/media/....//....//appsettings.json")]
    public async Task Media_paths_cannot_escape_the_media_folder(string path)
    {
        var response = await api.CreateClient().GetAsync(path);
        response.StatusCode.ShouldNotBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldNotContain("ConnectionStrings");
    }

    [Fact]
    public async Task Malformed_requests_get_a_problem_document_without_internals()
    {
        var (client, _) = await api.RegisterAsync();
        var response = await client.PostAsync("/api/v1/reservations",
            new StringContent("{\"propertyId\": \"not-a-guid\", \"checkIn\": [}", Encoding.UTF8, "application/json"));

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        var body = await response.Content.ReadAsStringAsync();
        body.ShouldNotContain("   at ");
        body.ShouldNotContain("StaySphere.");
        body.ShouldNotContain("Exception");
    }

    [Fact]
    public async Task Cross_origin_requests_from_unknown_sites_are_not_allowed_to_read_responses()
    {
        var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/me");
        request.Headers.Add("Origin", "https://evil.example");
        request.Headers.Add("Access-Control-Request-Method", "GET");
        request.Headers.Add("Access-Control-Request-Headers", "authorization");

        var response = await api.CreateClient().SendAsync(request);

        response.Headers.Contains("Access-Control-Allow-Origin").ShouldBeFalse();
        response.Headers.Contains("Access-Control-Allow-Credentials").ShouldBeFalse();
    }

    // ---------- helpers ----------

    private HttpClient WithToken(string token)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private Task<string> SecurityStampAsync(Guid userId) => api.WithScopeAsync(sp =>
        sp.GetRequiredService<AppDbContext>().Users.Where(u => u.Id == userId).Select(u => u.SecurityStamp).FirstAsync());

    private static string Token(Guid userId, string stamp, string key, DateTime expires, bool admin = false)
    {
        var claims = new List<Claim> { new(JwtRegisteredClaimNames.Sub, userId.ToString()), new("sstamp", stamp) };
        if (admin) claims.Add(new Claim(ClaimTypes.Role, "Admin"));
        var credentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256);
        var notBefore = expires.AddMinutes(-30);
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken("staysphere", "staysphere-web", claims, notBefore, expires, credentials));
    }
}
