using StaySphere.Contracts.Search;
using StaySphere.Domain.Identity;

namespace StaySphere.Application.Abstractions;

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string hash, string password);
}

public interface IJwtTokenService
{
    (string Token, DateTimeOffset ExpiresAt) CreateAccessToken(User user);
}

public sealed record EmailMessage(string To, string Subject, string HtmlBody);

public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}

public sealed record StoredFile(string Key, string Url);

/// <summary>Blob storage abstraction (Azure Blob Storage in production, Azurite or local disk in development).</summary>
/// <summary>Containers whose name starts with "private-" are never publicly readable; files are served only through the API.</summary>
public static class StorageContainers
{
    public const string MessageAttachments = "private-message-attachments";
    public static bool IsPrivate(string container) => container.StartsWith("private-", StringComparison.Ordinal);
}

public interface IFileStorageService
{
    Task<StoredFile> UploadAsync(string container, string key, Stream content, string contentType, CancellationToken cancellationToken);
    Task<Stream?> DownloadAsync(string container, string key, CancellationToken cancellationToken);
    Task DeleteAsync(string container, string key, CancellationToken cancellationToken);
    string GetReadUrl(string container, string key);
}

/// <param name="Fingerprint">64-bit perceptual hash (dHash, see <c>PhotoFingerprint</c>) of the decoded image, when computed.</param>
public sealed record ProcessedImage(byte[] Full, byte[] Thumbnail, string ContentType, string Extension, int Width, int Height, long? Fingerprint = null);

public interface IImageProcessor
{
    /// <summary>Validates by magic bytes and decoding, enforces limits, re-encodes (strips metadata) and creates a thumbnail.</summary>
    Task<Domain.Common.Result<ProcessedImage>> ProcessAsync(Stream input, CancellationToken cancellationToken);

    /// <summary>
    /// Same safety pipeline for 360° panoramas: must be equirectangular (2:1), up to 30 MB; re-encoded at up to 4096 px
    /// wide (exactly 2:1) so the viewer gets enough detail, plus a small thumbnail.
    /// </summary>
    Task<Domain.Common.Result<ProcessedImage>> ProcessPanoramaAsync(Stream input, CancellationToken cancellationToken);
}

public interface IMalwareScanner
{
    Task<bool> IsCleanAsync(byte[] content, CancellationToken cancellationToken);
}

public interface ICacheService
{
    Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken);
    Task SetAsync<T>(string key, T value, TimeSpan ttl, CancellationToken cancellationToken);
    Task RemoveAsync(string key, CancellationToken cancellationToken);

    async Task<T> GetOrCreateAsync<T>(string key, TimeSpan ttl, Func<CancellationToken, Task<T>> factory, CancellationToken cancellationToken)
    {
        var cached = await GetAsync<T>(key, cancellationToken);
        if (cached is not null) return cached;
        var value = await factory(cancellationToken);
        if (value is not null) await SetAsync(key, value, ttl, cancellationToken);
        return value;
    }
}

public interface IGeocodingService
{
    Task<IReadOnlyList<GeocodeResultDto>> SearchAsync(string query, CancellationToken cancellationToken);
}

public sealed record WeatherDay(DateOnly Date, double MinC, double MaxC, int WeatherCode, string Summary);

public sealed record WeatherResult(double Latitude, double Longitude, double? CurrentTempC, string? CurrentSummary, IReadOnlyList<WeatherDay> Daily, string Source);

/// <summary>Reference list of countries (REST Countries live, built-in list in mock mode or when the API is down).</summary>
public interface ICountryService
{
    Task<IReadOnlyList<Contracts.Search.CountryDto>> GetAllAsync(CancellationToken cancellationToken);
}

public interface IWeatherService
{
    Task<WeatherResult?> GetForecastAsync(double latitude, double longitude, CancellationToken cancellationToken);
}

public sealed record ExchangeRates(string Base, DateOnly Date, IReadOnlyDictionary<string, decimal> Rates, string Source);

public interface ICurrencyService
{
    Task<ExchangeRates> GetRatesAsync(string baseCurrency, CancellationToken cancellationToken);
}

public interface ITaxRateProvider
{
    decimal GetTaxPercent(string countryCode);
}

public sealed record QuoteTokenPayload(Guid PropertyId, DateOnly CheckIn, DateOnly CheckOut, int Guests, decimal Total, string Currency,
    string? CouponCode, DateTimeOffset ExpiresAt);

/// <summary>Signs server-computed quotes so the client cannot tamper with prices between quote and booking.</summary>
public interface IQuoteTokenService
{
    string Create(QuoteTokenPayload payload);
    QuoteTokenPayload? Read(string token);
}

/// <summary>Pushes real-time events to connected clients (SignalR in the API process; no-op elsewhere).</summary>
public interface IRealtimeNotifier
{
    Task SendToUserAsync(Guid userId, string method, object payload, CancellationToken cancellationToken);
}

public interface IPresenceTracker
{
    bool IsOnline(Guid userId);
}

public sealed record OutboundMessage(Guid MessageId, string Type, string Payload, string? CorrelationId);

/// <summary>Transport for integration events (Azure Service Bus or in-memory).</summary>
public interface IMessageBus
{
    Task PublishAsync(OutboundMessage message, CancellationToken cancellationToken);
}

/// <summary>The provider's verdict on an identity session.</summary>
/// <param name="Status">Pending (the user hasn't finished or the provider is still processing), Verified or Failed.</param>
public sealed record IdentitySessionResult(string SessionId, IdentitySessionStatus Status, string? VerifiedName, string? FailureReason);

public enum IdentitySessionStatus
{
    Pending,
    Verified,
    Failed,
}

/// <summary>
/// Automated ID-document verification (Stripe Identity in production). The provider hosts the capture flow and keeps the
/// document images; StaySphere only learns the outcome. <see cref="Enabled"/> is false when only admin review is available.
/// </summary>
public interface IIdentityVerificationProvider
{
    bool Enabled { get; }
    Task<(string SessionId, string Url)> CreateSessionAsync(Guid userId, string returnUrl, CancellationToken cancellationToken);
    Task<IdentitySessionResult> GetSessionAsync(string sessionId, CancellationToken cancellationToken);
}

/// <param name="Bytes">The encoded image as returned by the model (PNG or JPEG).</param>
public sealed record GeneratedImage(byte[] Bytes, string MimeType);

/// <summary>
/// Text-to-image generation (Gemini image models or Imagen). Used only to create demo illustrations: real listings must
/// show real photos of the place.
/// </summary>
public interface ITextToImageGenerator
{
    /// <summary>Null when generation is available; otherwise why not (e.g. no API key).</summary>
    string? DisabledReason { get; }
    Task<GeneratedImage> GenerateAsync(string prompt, string aspectRatio, CancellationToken cancellationToken);
}

/// <summary>Encrypts small secrets (door codes, Wi-Fi passwords) before they are stored. Authenticated and versioned.</summary>
public interface ISecretProtector
{
    string Protect(string plaintext);
    /// <summary>Null when the value can't be decrypted (tampered with, or encrypted under a key that's gone).</summary>
    string? Unprotect(string ciphertext);
}

/// <summary>The outcome of fetching an external calendar feed. NotModified when the conditional request matched.</summary>
public sealed record CalendarFetchResult(bool Success, bool NotModified, string? Body, string? ETag, DateTimeOffset? LastModified, string? Error)
{
    public static CalendarFetchResult Fail(string error) => new(false, false, null, null, null, error);
}

/// <summary>
/// Fetches another site's iCal feed. Implementations must only reach public internet addresses over HTTPS (the URL comes
/// from a host, so it must not become a way into the private network), limit size and time, and send conditional
/// requests when an ETag or Last-Modified is known.
/// </summary>
public interface ICalendarFetcher
{
    Task<CalendarFetchResult> FetchAsync(Uri url, string? etag, DateTimeOffset? lastModified, CancellationToken ct);
}
