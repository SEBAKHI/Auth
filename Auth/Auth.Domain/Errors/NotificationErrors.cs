using ErrorOr;

namespace Auth.Domain.Errors;

/// <summary>
/// Domain errors related to notification templates, layouts, and rendering.
/// </summary>
public static class NotificationErrors
{
    #region Type Errors

    public static Error TypeNotFound(Guid typeId) => Error.NotFound(
        code: "Notification.TypeNotFound",
        description: $"Notification type with ID '{typeId}' was not found.",
        metadata: new() { ["args"] = new object[] { typeId } });

    public static Error TypeNotFoundByCode(string code) => Error.NotFound(
        code: "Notification.TypeNotFoundByCode",
        description: $"Notification type with code '{code}' was not found.",
        metadata: new() { ["args"] = new object[] { code } });

    #endregion

    #region Template Errors

    public static Error TemplateNotFound(Guid templateId) => Error.NotFound(
        code: "Notification.TemplateNotFound",
        description: $"Notification template with ID '{templateId}' was not found.",
        metadata: new() { ["args"] = new object[] { templateId } });

    public static Error TemplateNotPublished(string typeCode) => Error.NotFound(
        code: "Notification.TemplateNotPublished",
        description: $"No published notification template exists for type '{typeCode}'.",
        metadata: new() { ["args"] = new object[] { typeCode } });

    public static Error DuplicateTemplate => Error.Conflict(
        code: "Notification.DuplicateTemplate",
        description: "A template for this type, application, and channel already exists.");

    public static Error VersionNotFound(Guid versionId) => Error.NotFound(
        code: "Notification.VersionNotFound",
        description: $"Template version with ID '{versionId}' was not found.",
        metadata: new() { ["args"] = new object[] { versionId } });

    public static Error TranslationNotFound(string languageCode) => Error.NotFound(
        code: "Notification.TranslationNotFound",
        description: $"No translation exists for language '{languageCode}'.",
        metadata: new() { ["args"] = new object[] { languageCode } });

    public static Error UnsupportedLanguage(string languageCode) => Error.Validation(
        code: "Notification.UnsupportedLanguage",
        description: $"Language '{languageCode}' is not supported.",
        metadata: new() { ["args"] = new object[] { languageCode } });

    public static Error NoDraftToPublish => Error.Conflict(
        code: "Notification.NoDraftToPublish",
        description: "The template has no pending draft version to publish.");

    public static Error DraftAlreadyExists => Error.Conflict(
        code: "Notification.DraftAlreadyExists",
        description: "The template already has a pending draft. Save or discard it before restoring another version.");

    public static Error NoDraftToDiscard => Error.Conflict(
        code: "Notification.NoDraftToDiscard",
        description: "The template has no pending draft version to discard.");

    public static Error DefaultLanguageTranslationRequired(string languageCode) => Error.Validation(
        code: "Notification.DefaultLanguageTranslationRequired",
        description: $"The draft must contain a translation for the template's default language '{languageCode}'.",
        metadata: new() { ["args"] = new object[] { languageCode } });

    public static Error CannotRemoveDefaultLanguageTranslation(string languageCode) => Error.Validation(
        code: "Notification.CannotRemoveDefaultLanguageTranslation",
        description: $"The default language translation '{languageCode}' cannot be removed.",
        metadata: new() { ["args"] = new object[] { languageCode } });

    public static Error NotPublished => Error.Conflict(
        code: "Notification.NotPublished",
        description: "The template is not currently published.");

    public static Error CannotUnpublishSystemTemplate => Error.Forbidden(
        code: "Notification.CannotUnpublishSystemTemplate",
        description: "The global template of a system notification type cannot be unpublished; critical flows depend on it.");

    public static Error CannotDeleteSystemGlobalTemplate => Error.Forbidden(
        code: "Notification.CannotDeleteSystemGlobalTemplate",
        description: "The global template of a system notification type cannot be deleted; critical flows depend on it.");

    public static Error ConcurrencyConflict => Error.Conflict(
        code: "Notification.ConcurrencyConflict",
        description: "The template was modified by someone else. Reload the latest draft and reapply your changes.");

    public static Error PublishTargetChanged => Error.Conflict(
        code: "Notification.PublishTargetChanged",
        description: "The saved draft selected for publishing has changed. Reload and review the latest draft before publishing.");

    public static Error UnpublishTargetChanged => Error.Conflict(
        code: "Notification.UnpublishTargetChanged",
        description: "The published version selected for unpublishing has changed. Reload and review the current publication before continuing.");

    #endregion

    #region Layout Errors

    public static Error LayoutNotFound(Guid layoutId) => Error.NotFound(
        code: "Notification.LayoutNotFound",
        description: $"Notification layout with ID '{layoutId}' was not found.",
        metadata: new() { ["args"] = new object[] { layoutId } });

    public static Error LayoutNotPublished => Error.NotFound(
        code: "Notification.LayoutNotPublished",
        description: "No published notification layout exists for this scope.");

    public static Error DuplicateLayout => Error.Conflict(
        code: "Notification.DuplicateLayout",
        description: "A layout for this application and channel already exists.");

    public static Error LayoutContentRequired => Error.Validation(
        code: "Notification.LayoutContentRequired",
        description: "The layout content cannot be empty.");

    public static Error LayoutContentSlotMissing => Error.Validation(
        code: "Notification.LayoutContentSlotMissing",
        description: "The layout does not render the message body: it must include the {{ content | raw }} slot, otherwise every message would arrive empty.");

    public static Error LayoutPublishTargetChanged => Error.Conflict(
        code: "Notification.LayoutPublishTargetChanged",
        description: "The saved layout draft selected for publishing has changed. Reload and review the latest draft before publishing.");

    public static Error LayoutCardColorInvalid => Error.Validation(
        code: "Notification.LayoutCardColorInvalid",
        description: "A card colour must be written as # followed by six hexadecimal digits, for example #1A1A1C, or left empty to use the default.");

    public static Error LayoutCardColorNotInLayout(string colour) => Error.Validation(
        code: "Notification.LayoutCardColorNotInLayout",
        description: $"The layout shows the logo, but its card colour {colour} appears nowhere in the layout, so the logo would sit inside a visible box. Set the card colour to the colour behind the logo, written #RRGGBB.",
        metadata: new() { ["args"] = new object[] { colour } });

    public static Error CannotDeleteGlobalLayout => Error.Conflict(
        code: "Notification.CannotDeleteGlobalLayout",
        description: "The global layout of a channel cannot be deleted: it wraps every email of that channel that has no application layout of its own.");

    public static Error LayoutFallbackMissing => Error.Conflict(
        code: "Notification.LayoutFallbackMissing",
        description: "This layout cannot be deleted: its channel has no published global layout for the application's messages to fall back to. Publish the channel's global layout first.");

    #endregion

    #region Rendering Errors

    public static Error InvalidTemplateSyntax(string details) => Error.Validation(
        code: "Notification.InvalidTemplateSyntax",
        description: $"The template contains invalid syntax: {details}",
        metadata: new() { ["args"] = new object[] { details } });

    public static Error UnknownVariables(string variableNames) => Error.Validation(
        code: "Notification.UnknownVariables",
        description: $"The template references variables that are not in the type's catalog: {variableNames}",
        metadata: new() { ["args"] = new object[] { variableNames } });

    public static Error RenderFailed(string details) => Error.Failure(
        code: "Notification.RenderFailed",
        description: $"Rendering the notification failed: {details}",
        metadata: new() { ["args"] = new object[] { details } });

    /// <param name="languageCode">The language whose content was refused.</param>
    /// <param name="place">Where it stopped, as it is written there: a tag, a tag and its attribute, or a variable.</param>
    /// <param name="host">The other site, empty when none is written.</param>
    public static Error UnsafeContent(string languageCode, string place, string host)
    {
        var site = host.Length == 0 ? "-" : host;
        return Error.Validation(
            code: "Notification.UnsafeContent",
            description: $"In language '{languageCode}', this content cannot be used because of {place} (site: {site}). A code or a link of the message must be shown at least once, and may stand only by itself in the text, or, for a link, at the start of a link's address. It is printed as it is, with no filter that changes it. From another site, a message may load only an ordinary image. Tags that hold another document or another kind of content, such as iframe, svg, link and script, cannot be used, and every tag, quote and comment must be closed. Write a < that does not start a tag as &lt;, and an end tag as its name alone. Check this content and the layout around it.",
            metadata: new() { ["args"] = new object[] { languageCode, place, site } });
    }

    public static Error ChannelNotSupported(string channel) => Error.Failure(
        code: "Notification.ChannelNotSupported",
        description: $"No delivery channel implementation is registered for '{channel}'.",
        metadata: new() { ["args"] = new object[] { channel } });

    public static Error SendFailed => Error.Failure(
        code: "Notification.SendFailed",
        description: "The notification could not be delivered.");

    #endregion

    #region Outbox Errors

    public static Error OutboxMessageNotFound(Guid messageId) => Error.NotFound(
        code: "Notification.OutboxMessageNotFound",
        description: $"Outbox message with ID '{messageId}' was not found.",
        metadata: new() { ["args"] = new object[] { messageId } });

    public static Error OutboxMessageNotRetryable => Error.Conflict(
        code: "Notification.OutboxMessageNotRetryable",
        description: "Only failed (Retry or Dead) messages can be requeued.");

    #endregion

    // Request-validation rules (ADR 0001): validators declare these with
    // WithErrorCode, and the validation behavior carries the offending property.

    public static readonly Error BodyHtmlRequired = Error.Validation(
        code: "Notification.BodyHtmlRequired",
        description: "Body is required.");

    public static readonly Error BodyHtmlTooLong = Error.Validation(
        code: "Notification.BodyHtmlTooLong",
        description: "Body is too large.");

    public static readonly Error BodyTextTooLong = Error.Validation(
        code: "Notification.BodyTextTooLong",
        description: "Body is too large.");

    public static readonly Error ChangeNoteTooLong = Error.Validation(
        code: "Notification.ChangeNoteTooLong",
        description: "Change note must not exceed 500 characters.");

    public static readonly Error ChannelInvalid = Error.Validation(
        code: "Notification.ChannelInvalid",
        description: "The notification channel is invalid.");

    public static readonly Error DefaultLanguageNotSupported = Error.Validation(
        code: "Notification.DefaultLanguageNotSupported",
        description: "This language is not supported.");

    public static readonly Error DefaultLanguageRequired = Error.Validation(
        code: "Notification.DefaultLanguageRequired",
        description: "Language is required.");

    public static readonly Error LanguageCodeNotSupported = Error.Validation(
        code: "Notification.LanguageCodeNotSupported",
        description: "This language is not supported.");

    public static readonly Error LanguageCodeRequired = Error.Validation(
        code: "Notification.LanguageCodeRequired",
        description: "Language is required.");

    public static readonly Error LayoutContentTooLong = Error.Validation(
        code: "Notification.LayoutContentTooLong",
        description: "Layout content is too large.");

    public static readonly Error LayoutNameRequired = Error.Validation(
        code: "Notification.LayoutNameRequired",
        description: "Layout name is required.");

    public static readonly Error LayoutNameTooLong = Error.Validation(
        code: "Notification.LayoutNameTooLong",
        description: "Layout name must not exceed 200 characters.");

    public static readonly Error LayoutStringsInvalidJson = Error.Validation(
        code: "Notification.LayoutStringsInvalidJson",
        description: "Layout strings must be a valid JSON object.");

    public static readonly Error PreviewLayoutContentRequired = Error.Validation(
        code: "Notification.PreviewLayoutContentRequired",
        description: "Layout content is required.");

    public static readonly Error PreviewLayoutContentTooLong = Error.Validation(
        code: "Notification.PreviewLayoutContentTooLong",
        description: "Layout content is too large.");

    public static readonly Error PreviewLayoutStringsInvalidJson = Error.Validation(
        code: "Notification.PreviewLayoutStringsInvalidJson",
        description: "Layout strings must be a valid JSON object.");

    public static readonly Error RecipientEmailInvalidFormat = Error.Validation(
        code: "Notification.RecipientEmailInvalidFormat",
        description: "Recipient email format is invalid.");

    public static readonly Error RecipientEmailRequired = Error.Validation(
        code: "Notification.RecipientEmailRequired",
        description: "Recipient email is required.");

    public static readonly Error RemovedLanguageNotSupported = Error.Validation(
        code: "Notification.RemovedLanguageNotSupported",
        description: "This language is not supported.");

    public static readonly Error SampleDataInvalidJson = Error.Validation(
        code: "Notification.SampleDataInvalidJson",
        description: "Sample data must be a valid JSON object.");

    public static readonly Error SubjectRequired = Error.Validation(
        code: "Notification.SubjectRequired",
        description: "Subject is required.");

    public static readonly Error SubjectTooLong = Error.Validation(
        code: "Notification.SubjectTooLong",
        description: "Subject must not exceed 500 characters.");

    public static readonly Error TranslationLanguageNotSupported = Error.Validation(
        code: "Notification.TranslationLanguageNotSupported",
        description: "This language is not supported.");

    public static readonly Error TranslationLanguageRequired = Error.Validation(
        code: "Notification.TranslationLanguageRequired",
        description: "Language is required.");

    public static readonly Error TypeDescriptionTooLong = Error.Validation(
        code: "Notification.TypeDescriptionTooLong",
        description: "Type description must not exceed 500 characters.");

    public static readonly Error TypeIdRequired = Error.Validation(
        code: "Notification.TypeIdRequired",
        description: "Notification type is required.");

    public static readonly Error TypeNameRequired = Error.Validation(
        code: "Notification.TypeNameRequired",
        description: "Type name is required.");

    public static readonly Error TypeNameTooLong = Error.Validation(
        code: "Notification.TypeNameTooLong",
        description: "Type name must not exceed 200 characters.");

    public static readonly Error VariablesInvalidJson = Error.Validation(
        code: "Notification.VariablesInvalidJson",
        description: "The variable catalog must be a valid JSON array.");
}
