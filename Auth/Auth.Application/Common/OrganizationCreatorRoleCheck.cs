namespace Auth.Application.Common;

/// <summary>
/// Decides whether an application offers organization creation right now, and with which role.
/// </summary>
/// <remarks>
/// The role's own facts are the shared rule of <see cref="ApplicationRoleUsabilityCheck"/>,
/// asked when an administrator saves the setting and again every time it is used: a role
/// deactivated, emptied, deleted or moved to another application makes organization creation
/// unavailable. It never lets the step grant a role the administrator did not choose, nor one that
/// would carry no organization claim at all.
/// </remarks>
public class OrganizationCreatorRoleCheck
{
    private readonly ApplicationRoleUsabilityCheck _roleUsability;

    public OrganizationCreatorRoleCheck(ApplicationRoleUsabilityCheck roleUsability)
    {
        _roleUsability = roleUsability;
    }

    /// <summary>
    /// Returns the application's creator role when the application offers
    /// organization creation right now: its own settings
    /// (<see cref="Auth.Domain.Entities.Application.OffersOrganizationCreation"/>)
    /// and the role's facts.
    /// </summary>
    public async Task<Guid?> GetAvailableCreatorRoleAsync(
        Auth.Domain.Entities.Application application,
        CancellationToken cancellationToken)
    {
        if (!application.OffersOrganizationCreation)
        {
            return null;
        }

        var codes = await _roleUsability.GetUsableCodesAsync(
            application.Id, application.OrganizationCreatorRoleId, cancellationToken);

        return codes is null ? null : application.OrganizationCreatorRoleId;
    }
}
