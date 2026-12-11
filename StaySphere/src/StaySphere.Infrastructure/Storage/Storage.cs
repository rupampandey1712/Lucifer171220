using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SkiaSharp;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Trust;
using StaySphere.Domain.Common;

namespace StaySphere.Infrastructure.Storage;

public sealed class StorageOptions
{
    public const string Section = "Storage";
    /// <summary>Blob (Azure Blob Storage / Azurite) or Local (disk, served by the API at /media).</summary>
    public string Provider { get; set; } = "Local";
    public string? ConnectionString { get; set; }
    /// <summary>e.g. https://ststaysphereprod.blob.core.windows.net — used with Managed Identity when no connection string is set.</summary>
    public string? AccountUrl { get; set; }
    /// <summary>Public base URL for blobs (CDN / Front Door in Azure, Azurite URL locally).</summary>
    public string? PublicBaseUrl { get; set; }
    public string LocalPath { get; set; } = ".data/media";
    public string LocalPublicBaseUrl { get; set; } = "/media";
}

public sealed class BlobFileStorageService(BlobServiceClient client, IOptions<StorageOptions> options) : IFileStorageService
{
    public async Task<StoredFile> UploadAsync(string container, string key, Stream content, string contentType, CancellationToken cancellationToken)
    {
        var isPrivate = StorageContainers.IsPrivate(container);
        var containerClient = client.GetBlobContainerClient(container);
        await containerClient.CreateIfNotExistsAsync(isPrivate ? PublicAccessType.None : PublicAccessType.Blob, cancellationToken: cancellationToken);
        var blob = containerClient.GetBlobClient(key);
        await blob.UploadAsync(content, new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = contentType, CacheControl = isPrivate ? "private, no-store" : "public, max-age=31536000, immutable" },
        }, cancellationToken);
        return new StoredFile(key, isPrivate ? string.Empty : GetReadUrl(container, key));
    }

    public async Task<Stream?> DownloadAsync(string container, string key, CancellationToken cancellationToken)
    {
        var blob = client.GetBlobContainerClient(container).GetBlobClient(key);
        if (!await blob.ExistsAsync(cancellationToken)) return null;
        return (await blob.DownloadStreamingAsync(cancellationToken: cancellationToken)).Value.Content;
    }

    public Task DeleteAsync(string container, string key, CancellationToken cancellationToken) =>
        client.GetBlobContainerClient(container).GetBlobClient(key).DeleteIfExistsAsync(cancellationToken: cancellationToken);

    public string GetReadUrl(string container, string key) =>
        options.Value.PublicBaseUrl is { Length: > 0 } baseUrl
            ? $"{baseUrl.TrimEnd('/')}/{container}/{key}"
            : client.GetBlobContainerClient(container).GetBlobClient(key).Uri.ToString();
}

public sealed class LocalFileStorageService(IOptions<StorageOptions> options) : IFileStorageService
{
    private string PublicRoot => Path.GetFullPath(options.Value.LocalPath);
    // Private containers live in a sibling folder that the /media static-file middleware never serves.
    private string PrivateRoot => PublicRoot.TrimEnd(Path.DirectorySeparatorChar) + "-private";

    public async Task<StoredFile> UploadAsync(string container, string key, Stream content, string contentType, CancellationToken cancellationToken)
    {
        var path = SafePath(container, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var file = File.Create(path);
        await content.CopyToAsync(file, cancellationToken);
        return new StoredFile(key, StorageContainers.IsPrivate(container) ? string.Empty : GetReadUrl(container, key));
    }

    public Task<Stream?> DownloadAsync(string container, string key, CancellationToken cancellationToken)
    {
        var path = SafePath(container, key);
        return Task.FromResult<Stream?>(File.Exists(path) ? File.OpenRead(path) : null);
    }

    public Task DeleteAsync(string container, string key, CancellationToken cancellationToken)
    {
        var path = SafePath(container, key);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    public string GetReadUrl(string container, string key) => $"{options.Value.LocalPublicBaseUrl.TrimEnd('/')}/{container}/{key}";

    private string SafePath(string container, string key)
    {
        var root = StorageContainers.IsPrivate(container) ? PrivateRoot : PublicRoot;
        var path = Path.GetFullPath(Path.Combine(root, container, key));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new InvalidOperationException("Invalid storage key.");
        return path;
    }
}

/// <summary>
/// Validates uploads by magic bytes AND by actually decoding them, enforces size/dimension limits, then re-encodes to
/// JPEG — which strips EXIF/GPS metadata and neutralises polyglot files — and produces a thumbnail.
/// </summary>
public sealed class SkiaImageProcessor(ILogger<SkiaImageProcessor> logger) : IImageProcessor
{
    public const int MaxBytes = 10 * 1024 * 1024;
    public const int MaxPixels = 40_000_000;
    private const int MaxEdge = 2400;
    private const int ThumbEdge = 480;

    public const int MaxPanoramaBytes = 30 * 1024 * 1024;
    public const int PanoramaWidth = 4096;
    public const int MinPanoramaWidth = 2000;

    public async Task<Result<ProcessedImage>> ProcessPanoramaAsync(Stream input, CancellationToken cancellationToken)
    {
        var read = await ReadAsync(input, MaxPanoramaBytes, cancellationToken);
        if (read.IsFailure) return read.Error!;
        var bytes = read.Value;
        if (!HasAllowedSignature(bytes)) return Error.Validation("image.type", "Only JPEG, PNG and WebP images are allowed.");

        try
        {
            using var codec = SKCodec.Create(new MemoryStream(bytes));
            if (codec is null) return Error.Validation("image.invalid", "The file is not a valid image.");
            var (width, height) = (codec.Info.Width, codec.Info.Height);
            if ((long)width * height > MaxPixels) return Error.Validation("image.dimensions", "Image dimensions are too large (max 8192×4096).");
            // Equirectangular 360° photos are exactly twice as wide as tall; allow 1% for cameras that crop a few pixels.
            if (Math.Abs(width - 2.0 * height) > width * 0.01)
                return Error.Validation("tour.not_360", "That isn't a 360° photo: a 360° panorama is twice as wide as it is tall (e.g. 6000×3000).");
            if (width < MinPanoramaWidth) return Error.Validation("image.too_small", $"360° photos must be at least {MinPanoramaWidth} pixels wide.");

            using var bitmap = SKBitmap.Decode(codec);
            if (bitmap is null) return Error.Validation("image.invalid", "The file is not a valid image.");
            var w = Math.Min(PanoramaWidth, width);
            var full = EncodeExact(bitmap, w, w / 2, 82);
            var thumb = EncodeExact(bitmap, 640, 320, 75);
            return new ProcessedImage(full, thumb, "image/jpeg", ".jpg", w, w / 2);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Panorama decode failed");
            return Error.Validation("image.invalid", "The file is not a valid image.");
        }
    }

    private static byte[] EncodeExact(SKBitmap source, int width, int height, int quality)
    {
        using var resized = source.Resize(new SKImageInfo(width, height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var image = SKImage.FromBitmap(resized);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
        return data.ToArray();
    }

    private static async Task<Result<byte[]>> ReadAsync(Stream input, int maxBytes, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > maxBytes) return Error.Validation("image.too_large", $"Images must be {maxBytes / 1024 / 1024} MB or smaller.");
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    public async Task<Result<ProcessedImage>> ProcessAsync(Stream input, CancellationToken cancellationToken)
    {
        var read = await ReadAsync(input, MaxBytes, cancellationToken);
        if (read.IsFailure) return read.Error!;
        var bytes = read.Value;
        if (!HasAllowedSignature(bytes)) return Error.Validation("image.type", "Only JPEG, PNG and WebP images are allowed.");

        try
        {
            using var codec = SKCodec.Create(new MemoryStream(bytes));
            if (codec is null) return Error.Validation("image.invalid", "The file is not a valid image.");
            if ((long)codec.Info.Width * codec.Info.Height > MaxPixels) return Error.Validation("image.dimensions", "Image dimensions are too large.");
            if (codec.Info.Width < 320 || codec.Info.Height < 240) return Error.Validation("image.too_small", "Images must be at least 320×240 pixels.");

            using var bitmap = SKBitmap.Decode(codec);
            if (bitmap is null) return Error.Validation("image.invalid", "The file is not a valid image.");
            var (full, w, h) = Encode(bitmap, MaxEdge, 85);
            var (thumb, _, _) = Encode(bitmap, ThumbEdge, 78);
            return new ProcessedImage(full, thumb, "image/jpeg", ".jpg", w, h, Fingerprint(bitmap));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Image decode failed");
            return Error.Validation("image.invalid", "The file is not a valid image.");
        }
    }

    /// <summary>
    /// Perceptual fingerprint (<see cref="PhotoFingerprint"/>): the image is shrunk to 144×128, then each 16×16 block is
    /// averaged into the 9×8 brightness grid. Averaging (rather than sampling 72 pixels) keeps the hash stable across
    /// re-encoding and resizing.
    /// </summary>
    public static long Fingerprint(SKBitmap source)
    {
        const int block = 16;
        using var small = source.Resize(new SKImageInfo(PhotoFingerprint.Width * block, PhotoFingerprint.Height * block, SKColorType.Rgba8888, SKAlphaType.Unpremul),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        var grid = new double[PhotoFingerprint.Width * PhotoFingerprint.Height];
        for (var y = 0; y < small.Height; y++)
            for (var x = 0; x < small.Width; x++)
            {
                var c = small.GetPixel(x, y);
                grid[y / block * PhotoFingerprint.Width + x / block] += 0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue;
            }

        return PhotoFingerprint.Compute(grid);
    }

    private static (byte[] Data, int Width, int Height) Encode(SKBitmap source, int maxEdge, int quality)
    {
        var scale = Math.Min(1.0, maxEdge / (double)Math.Max(source.Width, source.Height));
        var w = Math.Max(1, (int)Math.Round(source.Width * scale));
        var h = Math.Max(1, (int)Math.Round(source.Height * scale));
        using var resized = scale < 1.0 ? source.Resize(new SKImageInfo(w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)) : source.Copy();
        using var image = SKImage.FromBitmap(resized);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
        return (data.ToArray(), w, h);
    }

    public static bool HasAllowedSignature(ReadOnlySpan<byte> b) =>
        (b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) ||
        (b.Length > 8 && b[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) ||
        (b.Length > 12 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8));
}

/// <summary>
/// Malware-scanning port. In Azure, Defender for Storage scans the quarantine container; locally this is a no-op
/// that only rejects the EICAR test signature so the path can be exercised in tests.
/// </summary>
public sealed class BasicMalwareScanner : IMalwareScanner
{
    private static readonly byte[] Eicar = "X5O!P%@AP[4\\PZX54(P^)7CC)7}$EICAR"u8.ToArray();

    public Task<bool> IsCleanAsync(byte[] content, CancellationToken cancellationToken) =>
        Task.FromResult(content.AsSpan().IndexOf(Eicar) < 0);
}
