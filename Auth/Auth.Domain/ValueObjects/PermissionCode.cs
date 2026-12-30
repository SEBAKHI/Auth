using System.Text.RegularExpressions;
using Auth.Domain.Errors;
using ErrorOr;

namespace Auth.Domain.ValueObjects;

/// <summary>
/// Value object representing a permission code in the hierarchical permission system.
/// Supports colon-separated hierarchy (e.g., "crm:leads:read") and wildcard patterns ("crm:*", "*").
/// </summary>
public sealed partial class PermissionCode : IEquatable<PermissionCode>
{
    /// <summary>
    /// Gets the permission code value (lowercase).
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// Gets the hierarchy level: 0=global(*), 1=application, 2=resource, 3=action.
    /// </summary>
    public byte Level { get; }

    /// <summary>
    /// Gets whether this is a wildcard permission (ends with :* or is just *).
    /// </summary>
    public bool IsWildcard { get; }

    /// <summary>
    /// The one format of a permission code: <c>*</c>, or one or more segments of
    /// <c>[a-z0-9_-]</c> joined by <c>:</c>, optionally ending in <c>:*</c>. A <c>*</c>
    /// anywhere else (<c>*:*</c>, <c>users*</c>, <c>a:*:b</c>) is refused: <c>*:*</c>
    /// stripped of its <c>:*</c> is the global <c>*</c>, so its holder would cover the
    /// global wildcard. It ends at <c>\z</c>, not <c>$</c>, which also matches before a final
    /// newline (<c>users:read\n</c>). The create validator and the SDK's matcher use the same
    /// pattern.
    /// </summary>
    public const string Pattern = @"^(\*|[a-z0-9_\-]+(:[a-z0-9_\-]+)*(:\*)?)\z";

    /// <summary>The <c>Permissions.Code</c> column's size, and the longest code accepted.</summary>
    public const int MaxLength = 100;

    /// <summary>Whether <see cref="Value"/> has the format <see cref="Pattern"/> describes.</summary>
    private readonly bool _isWellFormed;

    private PermissionCode(string value)
    {
        Value = value;
        Level = CalculateLevel(value);
        IsWildcard = value == "*" || value.EndsWith(":*");
        _isWellFormed = CodeRegex().IsMatch(value.ToLowerInvariant());
    }

    /// <summary>
    /// Creates a validated PermissionCode from a raw string.
    /// Trims whitespace and normalizes to lowercase.
    /// </summary>
    public static ErrorOr<PermissionCode> Create(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return PermissionCodeErrors.Required;

        code = code.Trim().ToLowerInvariant();

        if (code.Length > MaxLength)
            return PermissionCodeErrors.TooLong;

        if (!CodeRegex().IsMatch(code))
            return PermissionCodeErrors.InvalidFormat;

        return new PermissionCode(code);
    }

    /// <summary>
    /// Creates a PermissionCode from a trusted source (database reconstruction). Skips validation.
    /// </summary>
    public static PermissionCode From(string value) => new(value);

    /// <summary>
    /// Checks if this permission code matches the required permission using wildcard logic.
    /// </summary>
    /// <param name="requiredPermission">The permission code to check against.</param>
    /// <returns>True if this permission grants access to the required permission.</returns>
    public bool Matches(string requiredPermission)
    {
        // Exact match
        if (string.Equals(Value, requiredPermission, StringComparison.OrdinalIgnoreCase))
            return true;

        // A code stored before its format was enforced (*:*, users*) is only ever
        // itself: expanded as a wildcard, *:* would cover the global *.
        if (!_isWellFormed)
            return false;

        // Global wildcard grants everything
        if (Value == "*")
            return true;

        // Wildcard matching (e.g., "crm:*" matches "crm:leads:read")
        if (Value.EndsWith(":*"))
        {
            var prefix = Value[..^2]; // Remove ":*"
            return requiredPermission.StartsWith(prefix + ":", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(requiredPermission, prefix, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    /// <summary>
    /// Gets the parent permission code (e.g., "crm:leads:read" -> "crm:leads:*").
    /// </summary>
    public string? GetParentCode()
    {
        if (Value == "*") return null;

        var lastColon = Value.LastIndexOf(':');
        if (lastColon <= 0) return "*";

        return Value[..lastColon] + ":*";
    }

    private static byte CalculateLevel(string code)
    {
        if (code == "*") return 0;
        return (byte)(code.Count(c => c == ':') + 1);
    }

    /// <summary>
    /// Converts a non-null PermissionCode to its underlying string value.
    /// A non-null PermissionCode always carries a non-null <see cref="Value"/>; use <c>?.Value</c>
    /// when the PermissionCode reference itself may be null.
    /// </summary>
    public static implicit operator string(PermissionCode code) => code.Value;

    public bool Equals(PermissionCode? other) => other is not null && string.Equals(Value, other.Value, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is PermissionCode other && Equals(other);
    public override int GetHashCode() => Value.GetHashCode(StringComparison.Ordinal);
    public override string ToString() => Value;

    public static bool operator ==(PermissionCode? left, PermissionCode? right)
    {
        if (left is null) return right is null;
        return left.Equals(right);
    }

    public static bool operator !=(PermissionCode? left, PermissionCode? right) => !(left == right);

    [GeneratedRegex(Pattern)]
    private static partial Regex CodeRegex();
}
