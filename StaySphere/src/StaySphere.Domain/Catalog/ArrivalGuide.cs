using StaySphere.Domain.Common;

namespace StaySphere.Domain.Catalog;

/// <summary>
/// The host's digital check-in for a listing: how to get there and in. The door code and Wi-Fi password are stored
/// encrypted (the ciphertext is produced outside the domain); the domain only decides who may see what, and when.
/// </summary>
public sealed class ArrivalGuide : AggregateRoot
{
    public const int MaxTextLength = 2000;
    public const int MaxSecretLength = 100;

    private ArrivalGuide() { }

    public Guid PropertyId { get; private set; }
    public string? Directions { get; private set; }
    public string? AccessInstructions { get; private set; }
    public string? Parking { get; private set; }
    public string? WifiName { get; private set; }
    public string? WifiPasswordCipher { get; private set; }
    public string? DoorCodeCipher { get; private set; }

    public static ArrivalGuide For(Guid propertyId, DateTimeOffset now) =>
        new() { PropertyId = propertyId, CreatedAt = now, UpdatedAt = now };

    public Result Update(string? directions, string? accessInstructions, string? parking, string? wifiName, DateTimeOffset now)
    {
        if (new[] { directions, accessInstructions, parking }.Any(t => t?.Length > MaxTextLength))
            return Error.Validation("arrival.length", $"Each section can be up to {MaxTextLength} characters.");
        if (wifiName?.Length > MaxSecretLength) return Error.Validation("arrival.wifi", "The Wi-Fi name is too long.");
        Directions = Clean(directions);
        AccessInstructions = Clean(accessInstructions);
        Parking = Clean(parking);
        WifiName = Clean(wifiName);
        UpdatedAt = now;
        return Result.Success();
    }

    /// <summary>Null keeps the stored secret, an empty ciphertext clears it.</summary>
    public void SetSecrets(string? doorCodeCipher, string? wifiPasswordCipher, DateTimeOffset now)
    {
        if (doorCodeCipher is not null) DoorCodeCipher = doorCodeCipher.Length == 0 ? null : doorCodeCipher;
        if (wifiPasswordCipher is not null) WifiPasswordCipher = wifiPasswordCipher.Length == 0 ? null : wifiPasswordCipher;
        UpdatedAt = now;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>When a guest may see the arrival guide and, separately, the secrets that open the door.</summary>
public static class ArrivalGuidePolicy
{
    /// <summary>Directions, parking and house rules: a week ahead is enough to plan the journey.</summary>
    public const int GuideDaysBefore = 7;

    public static DateOnly GuideFrom(DateOnly checkIn) => checkIn.AddDays(-GuideDaysBefore);

    /// <summary>
    /// Door code and Wi-Fi password: from the day before check-in (dates are compared in UTC, so this covers guests
    /// arriving early in time zones ahead of UTC) until the end of checkout day.
    /// </summary>
    public static DateOnly SecretsFrom(DateOnly checkIn) => checkIn.AddDays(-1);

    public static bool CanSeeGuide(DateOnly checkIn, DateOnly checkOut, DateOnly today) => today >= GuideFrom(checkIn) && today <= checkOut;

    public static bool CanSeeSecrets(DateOnly checkIn, DateOnly checkOut, DateOnly today) => today >= SecretsFrom(checkIn) && today <= checkOut;
}
