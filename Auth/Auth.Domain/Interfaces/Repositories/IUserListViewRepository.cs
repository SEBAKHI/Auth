using Auth.Domain.Entities;

namespace Auth.Domain.Interfaces.Repositories;

/// <summary>What storing a new view came to.</summary>
public enum UserListViewCreateOutcome
{
    /// <summary>Stored.</summary>
    Created,

    /// <summary>Its owner already keeps as many views as one person may. Nothing was written.</summary>
    LimitReached,

    /// <summary>Its owner already has a view with this name. Nothing was written.</summary>
    NameTaken
}

/// <summary>
/// Repository of the saved views of the Users page.
/// </summary>
public interface IUserListViewRepository
{
    /// <summary>The person's own views and every shared one, by name.</summary>
    Task<IReadOnlyList<UserListView>> GetVisibleToAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>A view by its id, whoever owns it.</summary>
    Task<UserListView?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Stores a new view while its owner keeps fewer than <paramref name="maxPerOwner"/>. The limit is part
    /// of the write: requests at the same moment never pass it together.
    /// </summary>
    Task<UserListViewCreateOutcome> TryCreateAsync(
        UserListView view, int maxPerOwner, CancellationToken cancellationToken);

    /// <summary>Writes everything a view holds. A view deleted since it was read stays deleted.</summary>
    /// <returns>False when its owner already has another one with this name.</returns>
    Task<bool> TryUpdateAsync(UserListView view, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a view that is <paramref name="userId"/>'s own, or, with <paramref name="mayDeleteShared"/>,
    /// one that is shared.
    /// </summary>
    /// <returns>False when there is no such view.</returns>
    Task<bool> DeleteAsync(Guid id, Guid userId, bool mayDeleteShared, CancellationToken cancellationToken);
}
