namespace StaySphere.Contracts.Reviews;

public sealed record CreateReviewRequest(Guid ReservationId, int Overall, int Cleanliness, int Accuracy, int Communication,
    int Location, int CheckIn, int Value, string Comment);

public sealed record ReviewResponseRequest(string Response);

public sealed record ReviewDto(Guid Id, Guid PropertyId, string PropertyTitle, Guid GuestId, string GuestName, string? GuestAvatarUrl,
    int Overall, int Cleanliness, int Accuracy, int Communication, int Location, int CheckIn, int Value,
    string Comment, string? HostResponse, DateTimeOffset? HostRespondedAt, string Status, DateTimeOffset CreatedAt);

public sealed record RatingSummaryDto(double Overall, double Cleanliness, double Accuracy, double Communication, double Location,
    double CheckIn, double Value, int Count);

public sealed record ModerateReviewRequest(bool Hide, string? Note);

public sealed record ReviewTagDto(string Code, string Label);

/// <summary>A digest of a listing's reviews. <paramref name="Engine"/> is "Rules" or the AI provider that wrote it.</summary>
public sealed record ReviewInsightsDto(string Summary, IReadOnlyList<string> Highlights, IReadOnlyList<string> Considerations,
    IReadOnlyList<ReviewTagDto> Tags, int ReviewCount, string Engine, DateTimeOffset GeneratedAt);
