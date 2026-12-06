using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Authentication.DelegationConsents;

/// <summary>
/// The person agrees, on the consent page, that the application may act for them (OI-293 P5).
/// Carries no origin, application or person: those come from the stored request the handle names
/// and from the single sign-on session.
/// </summary>
/// <param name="IdpSessionToken">The plain IdP session cookie value, if present.</param>
/// <param name="ClientId">The application code the page carries.</param>
/// <param name="AuthorizationRequestHandle">The handle of the stored authorize request the page serves.</param>
/// <param name="IpAddress">The browser's address, for the audit row.</param>
public record GrantDelegationConsentCommand(
    string? IdpSessionToken,
    string? ClientId,
    string? AuthorizationRequestHandle,
    string? IpAddress) : IRequest<ErrorOr<GrantDelegationConsentResult>>;

/// <summary>The agreement is kept, or the page must send the person to sign in (401).</summary>
public sealed record GrantDelegationConsentResult(bool SignInRequired)
{
    public static readonly GrantDelegationConsentResult SignIn = new(true);

    public static readonly GrantDelegationConsentResult Granted = new(false);
}
