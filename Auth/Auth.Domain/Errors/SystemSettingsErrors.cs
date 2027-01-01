using ErrorOr;

namespace Auth.Domain.Errors;

/// <summary>
/// Domain errors for the dynamic system-settings feature.
/// </summary>
public static class SystemSettingsErrors
{
    public static Error SectionNotFound(string sectionKey) => Error.NotFound(
        code: "SystemSettings.SectionNotFound",
        description: $"Unknown settings section: {sectionKey}.",
        metadata: new() { ["args"] = new object[] { sectionKey } });

    public static Error SectionReadOnly(string sectionKey) => Error.Validation(
        code: "SystemSettings.SectionReadOnly",
        description: $"The settings section '{sectionKey}' is read-only and cannot be changed from the console.",
        metadata: new() { ["args"] = new object[] { sectionKey } });

    public static Error UnknownField(string path) => Error.Validation(
        code: "SystemSettings.UnknownField",
        description: $"The field '{path}' is not an editable setting of this section.",
        metadata: new() { ["args"] = new object[] { path } });

    public static Error SecretManagedField(string path) => Error.Validation(
        code: "SystemSettings.SecretManagedField",
        description: $"The field '{path}' holds secret material and is managed in Secret Management, not here.",
        metadata: new() { ["args"] = new object[] { path } });

    public static Error InvalidFieldValue(string path, string detail) => Error.Validation(
        code: "SystemSettings.InvalidFieldValue",
        description: $"The value for '{path}' is invalid: {detail}",
        metadata: new() { ["args"] = new object[] { path, detail } });

    public static Error ConcurrencyConflict => Error.Conflict(
        code: "SystemSettings.ConcurrencyConflict",
        description: "The section was modified by someone else since you loaded it. Reload and reapply your changes.");

    /// <summary>
    /// A save or reset that would leave sign-up without a password while email is off
    /// (OI-215): such accounts sign in only with an emailed code, which nothing could
    /// deliver. <paramref name="path"/> is the field of the section being saved:
    /// <c>PasswordAtSignUp</c> in Registration, <c>Enabled</c> in Email.
    /// </summary>
    public static Error PasswordlessSignUpRequiresEmail(string path) => Error.Validation(
        code: "SystemSettings.PasswordlessSignUpRequiresEmail",
        description: $"'{path}' cannot be saved this way: sign-up without a password needs email sending on, because such accounts sign in with a code sent by email.",
        metadata: new() { ["args"] = new object[] { path } });

    public static Error EmailSendingDisabled => Error.Validation(
        code: "SystemSettings.EmailSendingDisabled",
        description: "Email sending is disabled (Email:Enabled is off), so there is nothing to test.");

    public static Error TestEmailFailed(string detail) => Error.Failure(
        code: "SystemSettings.TestEmailFailed",
        description: $"The test email could not be sent: {detail}",
        metadata: new() { ["args"] = new object[] { detail } });

    // Platform appearance (PlatformTheme.Create). The slot argument is the
    // request member the error concerns: "base", "theme" or "chart", or one of
    // the colours that may be left out: "card", "cardBorder", "sidebar",
    // "sidebarActive".

    public static Error ThemeChoiceRequired(string slot) => Error.Validation(
        code: "SystemSettings.ThemeChoiceRequired",
        description: $"The '{slot}' colour must be chosen.",
        metadata: new() { ["args"] = new object[] { slot } });

    public static Error ThemeUnknownColor(string slot, string value) => Error.Validation(
        code: "SystemSettings.ThemeUnknownColor",
        description: $"'{value}' is not a colour that can be chosen for '{slot}'.",
        metadata: new() { ["args"] = new object[] { slot, value } });

    public static Error ThemeColorUnavailableForBase(string slot, string value) => Error.Validation(
        code: "SystemSettings.ThemeColorUnavailableForBase",
        description: $"'{value}' cannot be combined with the chosen base colour for '{slot}'. Choose the base colour itself or one of the colourful themes.",
        metadata: new() { ["args"] = new object[] { slot, value } });

    public static Error ThemeCustomColorInvalid(string slot) => Error.Validation(
        code: "SystemSettings.ThemeCustomColorInvalid",
        description: $"A custom '{slot}' colour needs a light-mode and a dark-mode colour, each written as #rrggbb.",
        metadata: new() { ["args"] = new object[] { slot } });

    public static Error ThemeUnknownRadius(string value) => Error.Validation(
        code: "SystemSettings.ThemeUnknownRadius",
        description: $"'{value}' is not a radius that can be chosen.",
        metadata: new() { ["args"] = new object[] { value } });

    public static Error ThemeUnknownMenuAccent(string value) => Error.Validation(
        code: "SystemSettings.ThemeUnknownMenuAccent",
        description: $"'{value}' is not a menu accent that can be chosen.",
        metadata: new() { ["args"] = new object[] { value } });

    public static Error ThemeUnknownHeaderIconSize(string value) => Error.Validation(
        code: "SystemSettings.ThemeUnknownHeaderIconSize",
        description: $"'{value}' is not a header icon size that can be chosen. Choose small or default.",
        metadata: new() { ["args"] = new object[] { value } });

    // The size choices. The slot argument is "controlSize" or "tableRowHeight",
    // with "Tablet" or "Phone" after it for a height of that device.

    public static Error ThemeUnknownSize(string slot, string value) => Error.Validation(
        code: "SystemSettings.ThemeUnknownSize",
        description: $"'{value}' is not a size that can be chosen for '{slot}'. Choose compact, default, comfortable or custom.",
        metadata: new() { ["args"] = new object[] { slot, value } });

    public static Error ThemeCustomSizeOutOfRange(string slot, int minPx, int maxPx) => Error.Validation(
        code: "SystemSettings.ThemeCustomSizeOutOfRange",
        description: $"A custom '{slot}' needs a height in whole pixels from {minPx} to {maxPx}.",
        metadata: new() { ["args"] = new object[] { slot, minPx, maxPx } });

    public static Error ThemeRowHeightBelowControlHeight(int rowPx, int controlPx, string rowSlot) => Error.Validation(
        code: "SystemSettings.ThemeRowHeightBelowControlHeight",
        description: $"The table row height '{rowSlot}' ({rowPx}px) cannot be lower than the control height ({controlPx}px) on the same device.",
        metadata: new() { ["args"] = new object[] { rowPx, controlPx, rowSlot } });

    // Request-validation rules (ADR 0001): validators declare these with
    // WithErrorCode, and the validation behavior carries the offending property.

    public static readonly Error FaviconUrlTooLong = Error.Validation(
        code: "SystemSettings.FaviconUrlTooLong",
        description: "URL must not exceed 500 characters.");

    public static readonly Error LogoUrlDarkTooLong = Error.Validation(
        code: "SystemSettings.LogoUrlDarkTooLong",
        description: "URL must not exceed 500 characters.");

    public static readonly Error LogoUrlTooLong = Error.Validation(
        code: "SystemSettings.LogoUrlTooLong",
        description: "URL must not exceed 500 characters.");

    public static readonly Error PlatformNameRequired = Error.Validation(
        code: "SystemSettings.PlatformNameRequired",
        description: "Name is required.");

    public static readonly Error PlatformNameTooLong = Error.Validation(
        code: "SystemSettings.PlatformNameTooLong",
        description: "Name must not exceed 200 characters.");

    public static readonly Error SectionKeyRequired = Error.Validation(
        code: "SystemSettings.SectionKeyRequired",
        description: "Section key is required.");

    public static readonly Error SectionKeyTooLong = Error.Validation(
        code: "SystemSettings.SectionKeyTooLong",
        description: "Section key must not exceed 64 characters.");
}
