namespace Auth_API.Modules.OrganizationManagement.Contracts;

/// <summary>
/// Request that names an organization invitation by the token its email carried.
/// </summary>
public record InvitationTokenRequest
{
    /// <summary>
    /// Gets the invitation token received via email.
    /// </summary>
    public string Token { get; init; } = string.Empty;
}
