namespace Auth_API.Modules.Authentication.Contracts;

/// <summary>
/// The organization-creation step: <c>clientId</c> and either <c>name</c>
/// (create an organization) or <c>organizationId</c> (set up one the user
/// already owns). When both are sent, <c>organizationId</c> wins.
/// <c>authRequest</c> is the handle of the stored authorize request the page
/// serves, when it has one (OI-150).
/// </summary>
public record SetUpOrganizationRequest
{
    public string? ClientId { get; init; }

    public string? Name { get; init; }

    public Guid? OrganizationId { get; init; }

    public string? AuthRequest { get; init; }
}

/// <summary>The organization now set up for the application.</summary>
public record SetUpOrganizationResponse(Guid OrganizationId);

/// <summary>
/// The consent page's Agree (OI-293 P5): the running sign-in request, by <c>clientId</c> and the
/// handle <c>authRequest</c>, and nothing else. The person, the application and the program
/// address come from the single sign-on session and the stored request.
/// </summary>
public record GrantDelegationConsentRequest
{
    public string? ClientId { get; init; }

    public string? AuthRequest { get; init; }
}
