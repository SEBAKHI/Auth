namespace Auth.Domain.Events;

/// <summary>
/// One field of an account's profile that changed, with its value before and after.
/// </summary>
/// <param name="Field">The field, by a name of <see cref="ProfileFields"/>.</param>
/// <param name="From">The value before; null when there was none.</param>
/// <param name="To">The value after; null when there is none.</param>
/// <remarks>
/// A phone number is stored encrypted, so it never travels here whole: both of its values keep
/// the last digits alone.
/// </remarks>
public sealed record ProfileFieldChange(string Field, string? From, string? To);

/// <summary>The names <see cref="ProfileFieldChange.Field"/> takes; they reach the audit log unchanged.</summary>
public static class ProfileFields
{
    public const string FirstName = "firstName";
    public const string LastName = "lastName";
    public const string PhoneNumber = "phoneNumber";
    public const string PreferredLanguage = "preferredLanguage";
    public const string TimeZone = "timeZone";
    public const string Theme = "theme";
}
