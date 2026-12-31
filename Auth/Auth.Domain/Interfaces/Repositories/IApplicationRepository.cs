using AppEntity = Auth.Domain.Entities.Application;

namespace Auth.Domain.Interfaces.Repositories;

/// <summary>
/// Repository interface for application operations.
/// </summary>
public interface IApplicationRepository
{
    /// <summary>
    /// Gets an application by its ID. Soft-deleted applications are excluded.
    /// </summary>
    Task<AppEntity?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Gets an application by its ID including soft-deleted records. For
    /// historical name resolution (e.g. audit views) only — never for
    /// operational or credential paths.
    /// </summary>
    Task<AppEntity?> GetByIdIncludingDeletedAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// The back-channel logout registration of an application (OI-155 PR B2): its code, whether
    /// it is switched on, and its address. Soft-deleted applications are excluded, so a deleted
    /// application is told nothing.
    /// </summary>
    Task<Auth.Domain.ReadModels.Authentication.BackchannelLogoutRegistration?> GetBackchannelLogoutRegistrationAsync(
        Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// <see cref="GetByIdIncludingDeletedAsync"/> for several ids in one read: the
    /// applications found, soft-deleted ones included, so a list can show their names
    /// and tell which are deleted. Never for operational or credential paths.
    /// </summary>
    Task<IReadOnlyList<AppEntity>> GetByIdsIncludingDeletedAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken);

    /// <summary>
    /// Gets an application by its code.
    /// </summary>
    Task<AppEntity?> GetByCodeAsync(string code, CancellationToken cancellationToken);

    /// <summary>
    /// Gets all applications.
    /// </summary>
    Task<IReadOnlyList<AppEntity>> GetAllAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Gets all active applications.
    /// </summary>
    Task<IReadOnlyList<AppEntity>> GetActiveAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Checks if an application code exists, including soft-deleted records —
    /// a deleted application's code stays reserved.
    /// </summary>
    Task<bool> ExistsByCodeAsync(string code, CancellationToken cancellationToken);

    /// <summary>
    /// Whether another application already has <paramref name="resourceUri"/> as its resource
    /// address (OI-293 P1), soft-deleted ones included, as for the code. Compared exactly as
    /// the unique index compares; one indexed <c>EXISTS</c>.
    /// </summary>
    /// <param name="resourceUri">The address, as it would be stored.</param>
    /// <param name="exceptApplicationId">The application being saved, which may keep its own; null on create.</param>
    /// <param name="cancellationToken">The request's cancellation token.</param>
    Task<bool> IsResourceUriInUseAsync(string resourceUri, Guid? exceptApplicationId, CancellationToken cancellationToken);

    /// <summary>
    /// Creates a new application.
    /// </summary>
    Task<AppEntity> CreateAsync(AppEntity application, CancellationToken cancellationToken);

    /// <summary>
    /// Updates an existing application.
    /// </summary>
    Task UpdateAsync(AppEntity application, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the application's machine directory consent
    /// (<see cref="AppEntity.AllowMachineOrganizationsRead"/>) and its modification stamp, and
    /// nothing else. <see cref="UpdateAsync"/> never writes the consent.
    /// </summary>
    /// <returns>
    /// True when the stored consent changed; false when the application no longer exists or the
    /// stored consent already had that value.
    /// </returns>
    Task<bool> UpdateMachineOrganizationsReadAsync(AppEntity application, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the application's own appearance (<see cref="AppEntity.Theme"/> and
    /// <see cref="AppEntity.ThemeEnabled"/>) and its modification stamp, and nothing else.
    /// <see cref="UpdateAsync"/> never writes the appearance.
    /// </summary>
    /// <returns>True when the row was written; false when the application no longer exists.</returns>
    Task<bool> UpdateAppearanceAsync(AppEntity application, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the logo's height on the sign-in pages (<see cref="AppEntity.LogoHeight"/>) and the
    /// modification stamp, and nothing else. <see cref="UpdateAsync"/> never writes the height.
    /// </summary>
    /// <returns>True when the row was written; false when the application no longer exists.</returns>
    Task<bool> UpdateLogoHeightAsync(AppEntity application, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the panel of the application's sign-in pages (<see cref="AppEntity.LoginPanelShown"/>
    /// and <see cref="AppEntity.LoginPlatformLogoShown"/>) and the modification stamp, and nothing
    /// else. <see cref="UpdateAsync"/> never writes either.
    /// </summary>
    /// <returns>True when the row was written; false when the application no longer exists.</returns>
    Task<bool> UpdateLoginPanelAsync(AppEntity application, CancellationToken cancellationToken);

    /// <summary>
    /// Soft-deletes an application and revokes its API and webhook keys in the
    /// same transaction. <paramref name="deletedBy"/> is the acting user.
    /// </summary>
    Task DeleteAsync(Guid id, Guid deletedBy, CancellationToken cancellationToken);

    /// <summary>
    /// Gets applications with pagination and optional filtering.
    /// <paramref name="sortBy"/> accepts the allow-listed field names in
    /// <see cref="Constants.SortFields.Applications"/>; null keeps the default order.
    /// </summary>
    Task<(IReadOnlyList<AppEntity> Applications, int TotalCount)> GetPagedAsync(
        int pageNumber,
        int pageSize,
        string? search,
        bool? isActive,
        string? sortBy,
        Enums.SortDirection sortDirection,
        CancellationToken cancellationToken);

    /// <summary>
    /// Checks whether any user is still attached to the application — invited on
    /// its access list, holding an app-scoped role directly, or holding one
    /// through an organization. The single-boolean form of the same question
    /// <see cref="GetUsersPagedAsync"/> answers as a list; the two must agree,
    /// or the console shows users on an application the delete guard says is
    /// empty.
    /// </summary>
    /// <remarks>
    /// An application open to everyone has no explicit attachments, so this is
    /// false for it however many people sign in — otherwise open applications
    /// could never be deleted.
    /// </remarks>
    Task<bool> HasActiveUserAssignmentsAsync(Guid applicationId, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the applications an organization is allowed to enable: switched on,
    /// open to everyone, and not already enabled for that organization.
    /// Restricted applications are excluded because they admit only the users on
    /// their own access list, so an organization can never enable one.
    /// </summary>
    Task<IReadOnlyList<ReadModels.Access.AvailableApplicationRow>> GetAvailableForOrganizationAsync(
        Guid organizationId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Checks if an application is enabled for any organizations.
    /// </summary>
    Task<bool> HasActiveOrganizationsAsync(Guid applicationId, CancellationToken cancellationToken);

    /// <summary>
    /// Gets roles for an application. <paramref name="sortBy"/> accepts the
    /// allow-listed field names in <see cref="Constants.SortFields.Roles"/>.
    /// </summary>
    Task<IReadOnlyList<Auth.Domain.Entities.Role>> GetRolesAsync(
        Guid applicationId,
        string? sortBy,
        Enums.SortDirection sortDirection,
        CancellationToken cancellationToken);

    /// <summary>
    /// Gets permissions for an application. <paramref name="sortBy"/> accepts the
    /// allow-listed field names in <see cref="Constants.SortFields.Permissions"/>.
    /// </summary>
    Task<IReadOnlyList<Auth.Domain.Entities.Permission>> GetPermissionsAsync(
        Guid applicationId,
        string? sortBy,
        Enums.SortDirection sortDirection,
        CancellationToken cancellationToken);

    /// <summary>
    /// Gets the distinct users holding an active role assignment scoped to the
    /// application (direct or through an organization), with pagination.
    /// <paramref name="sortBy"/> accepts the allow-listed field names in
    /// <see cref="Constants.SortFields.ApplicationUsers"/>.
    /// </summary>
    Task<(IReadOnlyList<ReadModels.Access.ApplicationUserRow> Users, int TotalCount)> GetUsersPagedAsync(
        Guid applicationId,
        int pageNumber,
        int pageSize,
        string? searchTerm,
        string? sortBy,
        Enums.SortDirection sortDirection,
        CancellationToken cancellationToken);

    /// <summary>
    /// Gets the organizations that have the application enabled (including
    /// inactive enablement links), with pagination. <paramref name="sortBy"/>
    /// accepts the allow-listed field names in
    /// <see cref="Constants.SortFields.ApplicationOrganizations"/>.
    /// </summary>
    Task<(IReadOnlyList<ReadModels.Access.ApplicationOrganizationRow> Organizations, int TotalCount)> GetOrganizationsPagedAsync(
        Guid applicationId,
        int pageNumber,
        int pageSize,
        string? searchTerm,
        string? sortBy,
        Enums.SortDirection sortDirection,
        CancellationToken cancellationToken);
}
