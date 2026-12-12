using StaySphere.Domain.Common;

namespace StaySphere.Domain.Engagement;

public sealed class Favorite
{
    private Favorite() { }

    public Favorite(Guid userId, Guid propertyId, DateTimeOffset at)
    {
        UserId = userId;
        PropertyId = propertyId;
        CreatedAt = at;
    }

    public Guid UserId { get; private set; }
    public Guid PropertyId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
}

/// <summary>A guest ↔ host conversation, optionally in the context of a property/reservation.</summary>
public sealed class Conversation : AggregateRoot
{
    private readonly List<Message> _messages = [];

    private Conversation() { }

    public Guid PropertyId { get; private set; }
    public Guid? ReservationId { get; private set; }
    public Guid GuestId { get; private set; }
    public Guid HostId { get; private set; }
    public DateTimeOffset LastMessageAt { get; private set; }
    public Guid? GuestLastReadMessageId { get; private set; }
    public Guid? HostLastReadMessageId { get; private set; }
    public bool IsReported { get; private set; }
    public IReadOnlyCollection<Message> Messages => _messages;

    public static Result<Conversation> Start(Guid propertyId, Guid? reservationId, Guid guestId, Guid hostId, DateTimeOffset now)
    {
        if (guestId == hostId) return Error.Validation("conversation.self", "You cannot message yourself.");
        return new Conversation
        {
            PropertyId = propertyId,
            ReservationId = reservationId,
            GuestId = guestId,
            HostId = hostId,
            LastMessageAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    public bool IsParticipant(Guid userId) => userId == GuestId || userId == HostId;

    public Guid OtherParticipant(Guid userId) => userId == GuestId ? HostId : GuestId;

    public Result<Message> Send(Guid senderId, string body, DateTimeOffset now, MessageSafety safety = MessageSafety.None, string? language = null) =>
        Send(senderId, body, null, now, safety, language);

    /// <summary>
    /// Sends a message; with an attachment the text is optional (a caption). <paramref name="safety"/> records what the
    /// trust checks did to it (contact details masked, off-platform payment warning) so both sides see the right notice;
    /// <paramref name="language"/> is the detected language of the text (ISO 639-1), when known.
    /// </summary>
    public Result<Message> Send(Guid senderId, string body, MessageAttachment? attachment, DateTimeOffset now,
        MessageSafety safety = MessageSafety.None, string? language = null)
    {
        if (!IsParticipant(senderId)) return Error.Forbidden("conversation.not_participant", "You are not part of this conversation.");
        var text = body.Trim();
        if (text.Length > 4000 || (text.Length == 0 && attachment is null))
            return Error.Validation("message.length", "Messages must be between 1 and 4000 characters.");
        var message = new Message(Id, senderId, text, now, attachment) { Safety = safety, Language = text.Length == 0 ? null : language };
        _messages.Add(message);
        LastMessageAt = now;
        Raise(new MessageSentDomainEvent(Id, message.Id, senderId, OtherParticipant(senderId)));
        return message;
    }

    public void MarkRead(Guid userId, Guid messageId)
    {
        if (userId == GuestId) GuestLastReadMessageId = messageId;
        else if (userId == HostId) HostLastReadMessageId = messageId;
    }

    public void Report() => IsReported = true;
}

public sealed class Message : Entity
{
    private Message() { }

    internal Message(Guid conversationId, Guid senderId, string body, DateTimeOffset sentAt, MessageAttachment? attachment = null)
    {
        Attachment = attachment;
        ConversationId = conversationId;
        SenderId = senderId;
        Body = body;
        SentAt = sentAt;
    }

    public Guid ConversationId { get; private set; }
    public Guid SenderId { get; private set; }
    public string Body { get; private set; } = default!;
    public DateTimeOffset SentAt { get; private set; }
    public MessageAttachment? Attachment { get; private set; }
    public MessageSafety Safety { get; internal init; }
    /// <summary>Detected language of <see cref="Body"/> (ISO 639-1); null when too short or unclear to tell.</summary>
    public string? Language { get; internal init; }
}

/// <summary>
/// A message translated into one language, kept so each message is translated at most once per language (both
/// participants and every later view reuse it). <see cref="Text"/> has been through the same trust screening as messages.
/// </summary>
public sealed class MessageTranslation
{
    public const int MaxTextLength = 8000;

    private MessageTranslation() { }

    public MessageTranslation(Guid messageId, string language, string? sourceLanguage, string text, MessageSafety safety, string engine,
        Guid requestedById, DateTimeOffset createdAt)
    {
        MessageId = messageId;
        Language = language;
        SourceLanguage = sourceLanguage;
        Text = text.Length > MaxTextLength ? text[..MaxTextLength] : text;
        Safety = safety;
        Engine = engine;
        RequestedById = requestedById;
        CreatedAt = createdAt;
    }

    public Guid MessageId { get; private set; }
    /// <summary>The language translated into (ISO 639-1).</summary>
    public string Language { get; private set; } = default!;
    /// <summary>The language the model says the message was written in.</summary>
    public string? SourceLanguage { get; private set; }
    public string Text { get; private set; } = default!;
    /// <summary>What screening found in the translated text (it can reveal what the original hid, e.g. a scam phrase in another language).</summary>
    public MessageSafety Safety { get; private set; }
    public string Engine { get; private set; } = default!;
    /// <summary>Who asked for it: model calls are capped per user per day.</summary>
    public Guid RequestedById { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
}

/// <summary>What the trust checks did to a message.</summary>
[Flags]
public enum MessageSafety
{
    None = 0,
    /// <summary>Emails, phone numbers or links were hidden because there's no confirmed booking between the two yet.</summary>
    ContactMasked = 1,
    /// <summary>The message asks to pay outside StaySphere (bank transfer, gift cards, crypto, …).</summary>
    OffPlatformPayment = 2,
}

/// <summary>A file attached to a message. Stored privately; only conversation participants can download it.</summary>
public sealed record MessageAttachment(string StorageKey, string FileName, string ContentType, long SizeBytes)
{
    public const long MaxBytes = 5 * 1024 * 1024;
}

public sealed class Notification : Entity
{
    private Notification() { }

    public Guid UserId { get; private set; }
    public string Type { get; private set; } = default!;
    public string Title { get; private set; } = default!;
    public string Body { get; private set; } = default!;
    public string? Link { get; private set; }
    public bool IsRead { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static Notification Create(Guid userId, string type, string title, string body, string? link, DateTimeOffset now) =>
        new() { UserId = userId, Type = type, Title = title, Body = body, Link = link, CreatedAt = now };

    public void MarkRead() => IsRead = true;
}

public sealed record MessageSentDomainEvent(Guid ConversationId, Guid MessageId, Guid SenderId, Guid RecipientId) : IDomainEvent;

/// <summary>
/// A browser's Web Push subscription (RFC 8030). The endpoint is a capability URL at the browser's push service;
/// P256dh/Auth are the keys payloads are encrypted to (RFC 8291). One device = one endpoint; the latest user to
/// subscribe on that device owns it.
/// </summary>
public sealed class PushSubscription : Entity
{
    public const int MaxPerUser = 10;
    public const int MaxFailures = 5;

    private PushSubscription() { }

    public Guid UserId { get; private set; }
    public string Endpoint { get; private set; } = default!;
    /// <summary>SHA-256 of the endpoint (hex), for a short unique index.</summary>
    public string EndpointHash { get; private set; } = default!;
    public string P256dh { get; private set; } = default!;
    public string Auth { get; private set; } = default!;
    public string? Device { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? LastSuccessAt { get; private set; }
    public int ConsecutiveFailures { get; private set; }

    public static PushSubscription Create(Guid userId, string endpoint, string endpointHash, string p256dh, string auth, string? device, DateTimeOffset now) =>
        new() { UserId = userId, Endpoint = endpoint, EndpointHash = endpointHash, P256dh = p256dh, Auth = auth, Device = device, CreatedAt = now, UpdatedAt = now };

    /// <summary>The same browser subscribed again (new keys, or another user signed in on this device).</summary>
    public void Refresh(Guid userId, string p256dh, string auth, string? device, DateTimeOffset now) =>
        (UserId, P256dh, Auth, Device, UpdatedAt, ConsecutiveFailures) = (userId, p256dh, auth, device ?? Device, now, 0);

    /// <summary>The push service rotated the subscription (pushsubscriptionchange).</summary>
    public void Replace(string endpoint, string endpointHash, string p256dh, string auth, DateTimeOffset now) =>
        (Endpoint, EndpointHash, P256dh, Auth, UpdatedAt, ConsecutiveFailures) = (endpoint, endpointHash, p256dh, auth, now, 0);

    public void Delivered(DateTimeOffset now) => (LastSuccessAt, ConsecutiveFailures) = (now, 0);

    /// <returns>True when the subscription has failed too often in a row and should be dropped.</returns>
    public bool Failed() => ++ConsecutiveFailures >= MaxFailures;
}
