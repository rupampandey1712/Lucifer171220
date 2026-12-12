namespace StaySphere.Contracts.Engagement;

public sealed record StartConversationRequest(Guid PropertyId, Guid? ReservationId, string Message);
public sealed record SendMessageRequest(string Body);

public sealed record ConversationDto(Guid Id, Guid PropertyId, string PropertyTitle, string? PropertyImageUrl, Guid? ReservationId,
    Guid OtherUserId, string OtherUserName, string? OtherUserAvatarUrl, string? LastMessage, DateTimeOffset LastMessageAt, int UnreadCount,
    string? OtherUserLanguage = null);

public sealed record MessageDto(Guid Id, Guid ConversationId, Guid SenderId, string Body, DateTimeOffset SentAt, bool IsRead,
    MessageAttachmentDto? Attachment = null, MessageSafetyDto? Safety = null, string? Language = null);

/// <param name="Code">ISO 639-1 code.</param>
public sealed record LanguageDto(string Code, string Name, string NativeName);

/// <param name="Available">False when no AI model is configured: the app hides translation.</param>
public sealed record TranslationOptionsDto(bool Available, IReadOnlyList<LanguageDto> Languages);

/// <param name="Language">ISO 639-1 code to translate into; defaults to the reader's preferred language.</param>
public sealed record TranslateMessagesRequest(IReadOnlyList<Guid> MessageIds, string? Language = null);

/// <param name="Translated">False when the message was already in <paramref name="Language"/> (Text is then the original).</param>
/// <param name="Safety">A trust notice the translation revealed beyond the message's own (e.g. a payment scam in another language).</param>
public sealed record MessageTranslationDto(Guid MessageId, string Language, string? SourceLanguage, string Text, bool Translated,
    MessageSafetyDto? Safety = null);

/// <summary>A trust notice shown with a message.</summary>
/// <param name="Kind">"payment" (asks to pay outside StaySphere — a warning) or "contact" (contact details were hidden).</param>
/// <param name="Notice">Text for the viewer: the sender and the recipient see different wording.</param>
public sealed record MessageSafetyDto(string Kind, string Notice);

/// <param name="Url">Authenticated download URL (participants only).</param>
public sealed record MessageAttachmentDto(string FileName, string ContentType, long SizeBytes, string Url);

public sealed record AttachmentDownload(Stream Content, string FileName, string ContentType);

public sealed record NotificationDto(Guid Id, string Type, string Title, string Body, string? Link, bool IsRead, DateTimeOffset CreatedAt);

public sealed record WishlistSummaryDto(Guid Id, string Name, string OwnerName, bool IsOwner, int MemberCount, int ItemCount, string? CoverImageUrl);

public sealed record WishlistMemberDto(Guid UserId, string DisplayName, string? AvatarUrl, bool IsOwner);

/// <param name="MyVote">The signed-in member's vote: 1, -1 or 0.</param>
public sealed record WishlistItemDto(Properties.PropertyCardDto Property, int Score, int Up, int Down, int MyVote, string AddedBy,
    IReadOnlyList<string> LikedBy, IReadOnlyList<string> DislikedBy, bool CanRemove);

/// <param name="InviteUrl">Link anyone can use to join after signing in; the owner can reset it.</param>
public sealed record WishlistDto(Guid Id, string Name, bool IsOwner, string InviteUrl, IReadOnlyList<WishlistMemberDto> Members, IReadOnlyList<WishlistItemDto> Items);

public sealed record WishlistInvitePreviewDto(Guid Id, string Name, string OwnerName, int MemberCount, int ItemCount, bool AlreadyMember);

public sealed record CreateWishlistRequest(string Name);
public sealed record RenameWishlistRequest(string Name);
public sealed record AddWishlistItemRequest(Guid PropertyId);
public sealed record WishlistVoteRequest(int Value);
public sealed record JoinWishlistRequest(string Token);

/// <summary>Watch a stay's price. The price itself is always quoted server-side.</summary>
public sealed record CreatePriceAlertRequest(Guid PropertyId, DateOnly CheckIn, DateOnly CheckOut, int Guests, decimal? TargetTotal);

public sealed record PriceAlertDto(Guid Id, Guid PropertyId, string PropertyTitle, string? PropertyImageUrl, string City, DateOnly CheckIn,
    DateOnly CheckOut, int Guests, string Currency, decimal BaselineTotal, decimal CurrentTotal, decimal LowestTotal, decimal? TargetTotal,
    bool Available, string Status, DateTimeOffset LastCheckedAt, DateTimeOffset CreatedAt);

/// <summary>Web Push settings for the browser: the VAPID public key (base64url) to subscribe with.</summary>
public sealed record PushConfigDto(bool Enabled, string? PublicKey);

/// <summary>A browser's PushSubscription (endpoint + keys.p256dh + keys.auth, base64url). Device is a label such as "Chrome on Android".</summary>
public sealed record SavePushSubscriptionRequest(string Endpoint, string P256dh, string Auth, string? Device);

public sealed record RemovePushSubscriptionRequest(string Endpoint);

/// <summary>Sent by the service worker when the push service replaces a subscription; the old endpoint proves ownership.</summary>
public sealed record RenewPushSubscriptionRequest(string OldEndpoint, string Endpoint, string P256dh, string Auth);

/// <summary>What a push message carries to the service worker (encrypted end to end).</summary>
public sealed record PushPayload(Guid? Id, string Type, string Title, string Body, string? Link);
