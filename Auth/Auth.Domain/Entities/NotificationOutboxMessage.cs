using System.Diagnostics.CodeAnalysis;
using Auth.Domain.Enums;
using Auth.Domain.Primitives;

namespace Auth.Domain.Entities;

/// <summary>
/// One queued (pre-rendered) notification in the delivery log. Content is final
/// at enqueue time; the dispatcher only moves the delivery lifecycle. The row
/// doubles as an auditable record of what was sent, from which application,
/// by which template version, to whom, in which language, and who triggered it.
/// </summary>
public class NotificationOutboxMessage : EntityBase
{
    /// <summary>
    /// The longest recipient name the delivery log holds (<c>NotificationOutbox.RecipientName</c>,
    /// NVARCHAR(200)). A name is first plus last name (up to 100 each, with a space between)
    /// or, without one, the email address: longer than the column, it failed the insert, so
    /// every email to that account failed, security notices included.
    /// </summary>
    public const int RecipientNameMaxLength = 200;

    /// <summary>
    /// The longest subject the delivery log holds (<c>NotificationOutbox.Subject</c>, NVARCHAR(500)). A design's own
    /// subject fits it; rendered with the names it carries, it may be longer.
    /// </summary>
    public const int SubjectMaxLength = 500;

    public string NotificationTypeCode { get; private set; } = string.Empty;
    public NotificationChannelType Channel { get; private set; }
    public Guid? ApplicationId { get; private set; }
    public string Recipient { get; private set; } = string.Empty;
    public string? RecipientName { get; private set; }
    public Guid? RecipientUserId { get; private set; }
    public string LanguageCode { get; private set; } = string.Empty;
    public Guid? TemplateId { get; private set; }
    public Guid? TemplateVersionId { get; private set; }
    public int? TemplateVersionNumber { get; private set; }
    public string Subject { get; private set; } = string.Empty;
    public string BodyHtml { get; private set; } = string.Empty;
    public string? BodyText { get; private set; }
    public NotificationDeliveryStatus Status { get; private set; }
    public int AttemptCount { get; private set; }
    public DateTime NextAttemptAt { get; private set; }
    public DateTime? ClaimedAt { get; private set; }
    public DateTime? SentAt { get; private set; }
    public string? LastError { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public Guid? CreatedBy { get; private set; }

    private NotificationOutboxMessage() : base()
    {
    }

    public NotificationOutboxMessage(
        Guid id,
        string notificationTypeCode,
        NotificationChannelType channel,
        Guid? applicationId,
        string recipient,
        string? recipientName,
        Guid? recipientUserId,
        string languageCode,
        Guid? templateId,
        Guid? templateVersionId,
        int? templateVersionNumber,
        string subject,
        string bodyHtml,
        string? bodyText,
        NotificationDeliveryStatus status,
        int attemptCount,
        DateTime nextAttemptAt,
        DateTime? claimedAt,
        DateTime? sentAt,
        string? lastError,
        DateTime createdAt,
        Guid? createdBy) : base(id)
    {
        NotificationTypeCode = notificationTypeCode;
        Channel = channel;
        ApplicationId = applicationId;
        Recipient = recipient;
        RecipientName = recipientName;
        RecipientUserId = recipientUserId;
        LanguageCode = languageCode;
        TemplateId = templateId;
        TemplateVersionId = templateVersionId;
        TemplateVersionNumber = templateVersionNumber;
        Subject = subject;
        BodyHtml = bodyHtml;
        BodyText = bodyText;
        Status = status;
        AttemptCount = attemptCount;
        NextAttemptAt = nextAttemptAt;
        ClaimedAt = claimedAt;
        SentAt = sentAt;
        LastError = lastError;
        CreatedAt = createdAt;
        CreatedBy = createdBy;
    }

    /// <summary>
    /// Creates a pending outbox message ready for immediate dispatch.
    /// </summary>
    public static NotificationOutboxMessage Create(
        string notificationTypeCode,
        NotificationChannelType channel,
        Guid? applicationId,
        string recipient,
        string? recipientName,
        Guid? recipientUserId,
        string languageCode,
        Guid? templateId,
        Guid? templateVersionId,
        int? templateVersionNumber,
        string subject,
        string bodyHtml,
        string? bodyText,
        Guid? createdBy)
    {
        return new NotificationOutboxMessage
        {
            NotificationTypeCode = notificationTypeCode,
            Channel = channel,
            ApplicationId = applicationId,
            Recipient = recipient,
            RecipientName = Fit(recipientName, RecipientNameMaxLength),
            RecipientUserId = recipientUserId,
            LanguageCode = languageCode,
            TemplateId = templateId,
            TemplateVersionId = templateVersionId,
            TemplateVersionNumber = templateVersionNumber,
            Subject = Fit(subject, SubjectMaxLength),
            BodyHtml = bodyHtml,
            BodyText = bodyText,
            Status = NotificationDeliveryStatus.Pending,
            AttemptCount = 0,
            NextAttemptAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = createdBy
        };
    }

    /// <summary>
    /// At most <paramref name="length"/> characters of the text, never ending on the first half of a
    /// surrogate pair: a name or a rendered subject longer than its column must never cost the email itself.
    /// </summary>
    [return: NotNullIfNotNull(nameof(text))]
    private static string? Fit(string? text, int length)
    {
        if (text is null || text.Length <= length)
        {
            return text;
        }

        var cut = text[..length];
        return char.IsHighSurrogate(cut[^1]) ? cut[..^1] : cut;
    }
}
