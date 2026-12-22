using System.Text.Json;
using System.Text.RegularExpressions;
using Auth.Domain.Errors;
using Auth.Domain.Primitives;
using ErrorOr;

namespace Auth.Domain.Entities;

/// <summary>
/// A saved view of the console's Users page: a name for its filters, sort order and columns.
/// </summary>
/// <remarks>
/// It belongs to the person who saved it, who alone changes it, and is theirs alone until they
/// share it with everybody who can open the page. It grants nothing: the list is asked for with
/// the reader's own permissions. The server keeps the filters and the columns as the page wrote
/// them and holds only their size and shape; the page reads the filters back through the same
/// checks as its address.
/// </remarks>
public sealed partial class UserListView : EntityBase
{
    /// <summary>Longest name, in characters.</summary>
    public const int MaxNameLength = 80;

    /// <summary>Longest filters, in characters.</summary>
    public const int MaxQueryLength = 1000;

    /// <summary>Longest columns document, in characters.</summary>
    public const int MaxLayoutLength = 4000;

    /// <summary>Most views one person keeps, so the store cannot be farmed.</summary>
    public const int MaxPerOwner = 50;

    /// <summary>
    /// Gets who saved it, or null for a shared view whose owner's account was permanently deleted.
    /// </summary>
    public Guid? OwnerId { get; private set; }

    /// <summary>Gets the name, unique among its owner's views.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>Gets the filters and the sort order, as the page writes them in its address.</summary>
    public string Query { get; private set; } = string.Empty;

    /// <summary>Gets the columns: a JSON object the server does not read.</summary>
    public string Layout { get; private set; } = "{}";

    /// <summary>Gets whether everybody who can open the page sees it.</summary>
    public bool IsShared { get; private set; }

    /// <summary>Gets when it was saved.</summary>
    public DateTime CreatedAt { get; private set; }

    /// <summary>Gets when it was last changed.</summary>
    public DateTime? ModifiedAt { get; private set; }

    private UserListView()
    {
    }

    /// <summary>Rebuilds a stored view (persistence only).</summary>
    public UserListView(
        Guid id,
        Guid? ownerId,
        string name,
        string query,
        string layout,
        bool isShared,
        DateTime createdAt,
        DateTime? modifiedAt) : base(id)
    {
        OwnerId = ownerId;
        Name = name;
        Query = query;
        Layout = layout;
        IsShared = isShared;
        CreatedAt = createdAt;
        ModifiedAt = modifiedAt;
    }

    /// <summary>Saves a new view for <paramref name="ownerId"/>.</summary>
    public static ErrorOr<UserListView> Create(
        Guid ownerId, string name, string query, string layout, bool isShared, DateTime now)
    {
        var view = new UserListView { OwnerId = ownerId, CreatedAt = now };
        var written = view.Write(name, query, layout, isShared);
        return written.IsError ? written.Errors : view;
    }

    /// <summary>Replaces everything the view holds. Nobody but its owner may.</summary>
    public ErrorOr<Success> Change(
        Guid changedBy, string name, string query, string layout, bool isShared, DateTime now)
    {
        if (OwnerId != changedBy)
        {
            return UserListViewErrors.NotFound;
        }

        var written = Write(name, query, layout, isShared);
        if (!written.IsError)
        {
            ModifiedAt = now;
        }

        return written;
    }

    /// <summary>Whether the name fits: not blank, at most <see cref="MaxNameLength"/> characters.</summary>
    public static ErrorOr<Success> CheckName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return UserListViewErrors.NameRequired;
        }

        return name.Trim().Length > MaxNameLength ? UserListViewErrors.NameTooLong : Result.Success;
    }

    /// <summary>
    /// Whether the filters are a query string, percent-encoded, of at most <see cref="MaxQueryLength"/>
    /// characters. Empty is a view of the whole list, saved for its columns.
    /// </summary>
    public static ErrorOr<Success> CheckQuery(string? query) =>
        query is not null && query.Length <= MaxQueryLength && QueryRegex().IsMatch(query)
            ? Result.Success
            : UserListViewErrors.QueryInvalid;

    /// <summary>Whether the columns are a JSON object of at most <see cref="MaxLayoutLength"/> characters.</summary>
    public static ErrorOr<Success> CheckLayout(string? layout)
    {
        if (string.IsNullOrWhiteSpace(layout) || layout.Length > MaxLayoutLength)
        {
            return UserListViewErrors.LayoutInvalid;
        }

        try
        {
            using var document = JsonDocument.Parse(layout);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? Result.Success
                : UserListViewErrors.LayoutInvalid;
        }
        catch (JsonException)
        {
            return UserListViewErrors.LayoutInvalid;
        }
    }

    private ErrorOr<Success> Write(string name, string query, string layout, bool isShared)
    {
        var checks = new[] { CheckName(name), CheckQuery(query), CheckLayout(layout) };
        var errors = checks.Where(check => check.IsError).SelectMany(check => check.Errors).ToList();
        if (errors.Count > 0)
        {
            return errors;
        }

        Name = name.Trim();
        Query = query;
        Layout = layout;
        IsShared = isShared;
        return Result.Success;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9*._%=&+-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex QueryRegex();
}
