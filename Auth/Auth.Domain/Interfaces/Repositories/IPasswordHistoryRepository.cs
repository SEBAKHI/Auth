namespace Auth.Domain.Interfaces.Repositories;

/// <summary>
/// Repository interface for password history operations. A password joins the history in the transaction
/// that replaces it (<see cref="IUserRepository.ChangePasswordAsync"/> and the two beside it).
/// </summary>
public interface IPasswordHistoryRepository
{
    /// <summary>
    /// Gets recent password hashes for a user.
    /// </summary>
    Task<IReadOnlyList<string>> GetRecentHashesAsync(Guid userId, int count, CancellationToken cancellationToken);

    /// <summary>
    /// Cleans up old password history beyond the retention count.
    /// </summary>
    Task CleanupOldHistoryAsync(Guid userId, int keepCount, CancellationToken cancellationToken);
}
