using Auth.Domain.Entities;

namespace Auth.Domain.Interfaces.Repositories;

/// <summary>
/// Repository of the saved views of the Users page.
/// </summary>
public interface IUserListViewRepository
{
    /// <summary>The person's own views and every shared one, by name.</summary>
    Task<IReadOnlyList<UserListView>> GetVisibleToAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>A view by its id, whoever owns it.</summary>
    Task<UserListView?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>How many views the person keeps.</summary>
    Task<int> CountOwnedByAsync(Guid ownerId, CancellationToken cancellationToken);

    /// <summary>Stores a new view.</summary>
    /// <returns>False when its owner already has one with this name.</returns>
    Task<bool> TryCreateAsync(UserListView view, CancellationToken cancellationToken);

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
