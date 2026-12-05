using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Catalog;
using StaySphere.Contracts.Properties;
using StaySphere.Domain.Catalog;
using StaySphere.Infrastructure.Ai;
using StaySphere.Infrastructure.Persistence;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class DemoImageTests(ApiFactory api)
{
    private static byte[] Png(int width = 800, int height = 600)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap)) canvas.Clear(new SKColor(120, 170, 200));
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    // ---------- The real Gemini adapter against a local stub of the Gemini REST API ----------

    private sealed class StubGemini : IDisposable
    {
        private readonly HttpListener _listener = new();
        public ConcurrentQueue<(string Path, string? ApiKey, JsonNode Body)> Requests { get; } = new();
        public string BaseUrl { get; }

        public StubGemini()
        {
            var port = FreePort();
            BaseUrl = $"http://127.0.0.1:{port}/";
            _listener.Prefixes.Add(BaseUrl);
            _listener.Start();
            _ = Task.Run(LoopAsync);
        }

        private static int FreePort()
        {
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private async Task LoopAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync(); } catch (Exception) { return; }
                var body = await new StreamReader(ctx.Request.InputStream).ReadToEndAsync();
                var path = ctx.Request.Url!.AbsolutePath;
                Requests.Enqueue((path, ctx.Request.Headers["x-goog-api-key"], JsonNode.Parse(body)!));
                var data = Convert.ToBase64String(Png());
                object response = path.EndsWith(":predict", StringComparison.Ordinal)
                    ? new { predictions = new[] { new { bytesBase64Encoded = data, mimeType = "image/jpeg" } } }
                    : new { candidates = new[] { new { content = new { role = "model", parts = new[] { new { inlineData = new { mimeType = "image/png", data } } } } } } };
                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(response));
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        }

        public void Dispose() => _listener.Close();
    }

    [Fact]
    public async Task Gemini_image_models_are_called_with_image_output_and_the_aspect_ratio()
    {
        using var stub = new StubGemini();
        using var generator = new GeminiImageGenerator(new DemoImageOptions { Model = "gemini-2.5-flash-image", BaseUrl = stub.BaseUrl }, "test-key");

        var image = await generator.GenerateAsync("a bright living room", "4:3", CancellationToken.None);

        image.MimeType.ShouldBe("image/png");
        image.Bytes.ShouldBe(Png());
        var (path, key, body) = stub.Requests.Single();
        path.ShouldEndWith("/models/gemini-2.5-flash-image:generateContent");
        key.ShouldBe("test-key");
        body.ToJsonString().ShouldContain("a bright living room");
        body["generationConfig"]!["responseModalities"]!.AsArray().Select(m => m!.GetValue<string>()).ShouldContain("IMAGE");
        body["generationConfig"]!["imageConfig"]!["aspectRatio"]!.GetValue<string>().ShouldBe("4:3");
    }

    [Fact]
    public async Task Imagen_models_are_rejected_with_a_clear_message()
    {
        using var app = api.WithWebHostBuilder(b => { b.UseSetting("DemoImages:Model", "imagen-4.0-generate-001"); b.UseSetting("DemoImages:ApiKey", "test-key"); });
        var reason = await InScope(app, sp => Task.FromResult(sp.GetRequiredService<ITextToImageGenerator>().DisabledReason));
        reason!.ShouldContain("gemini-2.5-flash-image");
    }

    // ---------- Generate → store → apply ----------

    private sealed class FakeGenerator(Func<string, bool>? fail = null) : ITextToImageGenerator
    {
        public int Calls;
        public string? DisabledReason => null;

        public Task<GeneratedImage> GenerateAsync(string prompt, string aspectRatio, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            if (fail?.Invoke(prompt) == true) throw new InvalidOperationException("Model refused.");
            return Task.FromResult(new GeneratedImage(Png(), "image/png"));
        }
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> WithGenerator(ITextToImageGenerator generator, string mediaRoot) =>
        api.WithWebHostBuilder(b =>
        {
            b.UseSetting("Storage:LocalPath", mediaRoot);
            b.ConfigureTestServices(s => s.AddSingleton(generator));
        });

    private static async Task<T> InScope<T>(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> app, Func<IServiceProvider, Task<T>> action)
    {
        using var scope = app.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    [Fact]
    public async Task Generation_stores_every_image_once_and_resumes_after_failures()
    {
        var media = Path.Combine(Path.GetTempPath(), "staysphere-demo-" + Guid.NewGuid().ToString("N"));
        var total = DemoImageCatalog.All().Count;
        var flaky = new FakeGenerator(prompt => prompt.Contains("bathroom", StringComparison.Ordinal));
        using (var app = WithGenerator(flaky, media))
        {
            var first = await InScope(app, sp => sp.GetRequiredService<IDemoImageService>().GenerateAsync(false, null, CancellationToken.None));
            first.Failed.Count.ShouldBe(6, "one bathroom per style group");
            first.Generated.ShouldBe(total - 6);
        }

        var healthy = new FakeGenerator();
        using (var app = WithGenerator(healthy, media))
        {
            var second = await InScope(app, sp => sp.GetRequiredService<IDemoImageService>().GenerateAsync(false, null, CancellationToken.None));
            second.Generated.ShouldBe(6, "only the missing ones are generated (and paid for) again");
            second.Skipped.ShouldBe(total - 6);
            second.Failed.ShouldBeEmpty();
            healthy.Calls.ShouldBe(6);
        }

        Directory.GetFiles(Path.Combine(media, "property-images", "demo-ai"), "*_thumb.jpg").Length.ShouldBe(total);
        File.Exists(Path.Combine(media, "property-images", "demo-ai", "manifest.json")).ShouldBeTrue();
    }

    [Fact]
    public async Task Applying_replaces_only_placeholder_photos_and_labels_them()
    {
        var media = Path.Combine(Path.GetTempPath(), "staysphere-demo-" + Guid.NewGuid().ToString("N"));
        using var app = WithGenerator(new FakeGenerator(), media);
        var (_, host) = await api.RegisterHostAsync();
        var seeded = await api.CreatePublishedPropertyAsync(host.User.Id);
        var hostPhotos = await api.CreatePublishedPropertyAsync(host.User.Id);
        await api.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var p = await db.Properties.Include(x => x.Images).SingleAsync(x => x.Id == seeded);
            p.AddImage("https://picsum.photos/seed/x/1280/853", "https://picsum.photos/seed/x/480/320", null, 1280, 853);
            return await db.SaveChangesAsync();
        });

        await InScope(app, sp => sp.GetRequiredService<IDemoImageService>().GenerateAsync(false, null, CancellationToken.None));
        var report = await InScope(app, sp => sp.GetRequiredService<IDemoImageService>().ApplyAsync(CancellationToken.None));
        report.Listings.ShouldBeGreaterThanOrEqualTo(1);

        var detail = await (await app.CreateClient().GetAsync($"/api/v1/properties/{seeded}")).ReadAsync<PropertyDetailDto>();
        detail.Images.ShouldContain(i => i.Url == "https://example.test/1.jpg" && !i.AiGenerated, "a host's own photo is kept");
        detail.Images.ShouldNotContain(i => i.Url.StartsWith("https://picsum.photos/"));
        detail.Images.Count(i => i.AiGenerated).ShouldBe(5, "exterior, living, bedroom, kitchen, bathroom");
        detail.Images.Where(i => i.AiGenerated).ShouldAllBe(i => i.Url.Contains("/demo-ai/apartment-"));

        var untouched = await (await app.CreateClient().GetAsync($"/api/v1/properties/{hostPhotos}")).ReadAsync<PropertyDetailDto>();
        untouched.Images.ShouldAllBe(i => !i.AiGenerated);
    }

    [Fact]
    public async Task Without_a_key_generation_explains_how_to_enable_it()
    {
        var reason = await api.WithScopeAsync(sp => Task.FromResult(sp.GetRequiredService<ITextToImageGenerator>().DisabledReason));
        reason.ShouldNotBeNull();
        reason.ShouldContain("GEMINI_API_KEY");
    }
}
