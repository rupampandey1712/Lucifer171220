using Google.GenAI;
using Google.GenAI.Types;
using StaySphere.Application.Abstractions;
using GeneratedImage = StaySphere.Application.Abstractions.GeneratedImage;

namespace StaySphere.Infrastructure.Ai;

public sealed class DemoImageOptions
{
    public const string Section = "DemoImages";
    /// <summary>
    /// A Gemini image model (generateContent with image output). Imagen models are not supported: with an API key (the
    /// Gemini Developer API) the SDK only offers them through Vertex AI. Model names change often: check
    /// https://ai.google.dev/gemini-api/docs/image-generation for the current ones.
    /// </summary>
    public string Model { get; set; } = "gemini-2.5-flash-image";
    /// <summary>Never commit this. Falls back to AI:ApiKey, then the GEMINI_API_KEY / GOOGLE_API_KEY environment variables.</summary>
    public string? ApiKey { get; set; }
    /// <summary>Only for tests / proxies; defaults to Google's endpoint.</summary>
    public string? BaseUrl { get; set; }
    public int TimeoutSeconds { get; set; } = 120;
}

/// <summary>No key configured: explains how to enable generation instead of failing obscurely.</summary>
public sealed class DisabledImageGenerator(string reason) : ITextToImageGenerator
{
    public string? DisabledReason => reason;
    public Task<GeneratedImage> GenerateAsync(string prompt, string aspectRatio, CancellationToken cancellationToken) =>
        throw new InvalidOperationException(reason);
}

/// <summary>
/// Text-to-image through the official Google Gen AI SDK. Image generation needs a key with billing enabled on most
/// models (it is not part of the free tier the way chat largely is).
/// </summary>
public sealed class GeminiImageGenerator(DemoImageOptions options, string apiKey) : ITextToImageGenerator, IDisposable
{
    private readonly Client _client = new(apiKey: apiKey,
        httpOptions: new HttpOptions { BaseUrl = options.BaseUrl, Timeout = options.TimeoutSeconds * 1000 });

    public string? DisabledReason => null;

    public async Task<GeneratedImage> GenerateAsync(string prompt, string aspectRatio, CancellationToken cancellationToken)
    {
        var response = await _client.Models.GenerateContentAsync(options.Model, prompt,
            new GenerateContentConfig { ResponseModalities = ["IMAGE"], ImageConfig = new ImageConfig { AspectRatio = aspectRatio } }, cancellationToken);
        var part = response.Candidates?.SelectMany(c => c.Content?.Parts ?? []).FirstOrDefault(p => p.InlineData?.Data is { Length: > 0 });
        if (part?.InlineData is not { Data: { } data } blob)
        {
            var reason = response.Candidates?.FirstOrDefault()?.FinishReason?.ToString() ?? response.PromptFeedback?.BlockReason?.ToString();
            throw new InvalidOperationException($"No image returned{(reason is null ? "" : $" ({reason})")}. {response.Text}".Trim());
        }

        return new GeneratedImage(data, blob.MimeType ?? "image/png");
    }

    public void Dispose() => _client.Dispose();
}
