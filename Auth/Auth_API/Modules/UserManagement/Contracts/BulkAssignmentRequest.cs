namespace Auth_API.Modules.UserManagement.Contracts;

/// <summary>
/// The accounts to give a role or a permission to, and when it ends for all of them.
/// </summary>
public record BulkAssignmentRequest(
    IReadOnlyList<Guid>? UserIds,
    DateTime? ExpiresAt = null);
