using Auth.Domain.Entities;

namespace Auth.Application.DTOs;

/// <summary>A saved view of the Users page, as one reader sees it.</summary>
/// <param name="Id">The view.</param>
/// <param name="Name">Its name.</param>
/// <param name="Query">Its filters and sort order, as the page writes them in its address.</param>
/// <param name="Layout">Its columns, a JSON object.</param>
/// <param name="IsShared">Whether everybody who can open the page sees it.</param>
/// <param name="IsMine">Whether the reader saved it, and so may change it.</param>
/// <param name="OwnerName">Who saved it; null when that account is deleted.</param>
public sealed record UserListViewDto(
    Guid Id,
    string Name,
    string Query,
    string Layout,
    bool IsShared,
    bool IsMine,
    string? OwnerName)
{
    /// <summary>The view as <paramref name="readerId"/> sees it.</summary>
    public static UserListViewDto For(Guid readerId, UserListView view, string? ownerName) =>
        new(view.Id, view.Name, view.Query, view.Layout, view.IsShared, view.OwnerId == readerId, ownerName);
}
