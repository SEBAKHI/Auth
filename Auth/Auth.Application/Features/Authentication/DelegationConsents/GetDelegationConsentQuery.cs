using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Authentication.DelegationConsents;

/// <summary>
/// What the consent page shows the signed-in person (OI-293 P5): the program asking, by its
/// registered address, the application it signs in to, and the applications it would act in.
/// </summary>
/// <param name="IdpSessionToken">The plain IdP session cookie value, if present.</param>
/// <param name="ClientId">The application code the page carries.</param>
/// <param name="AuthorizationRequestHandle">The handle of the stored authorize request the page serves.</param>
public record GetDelegationConsentQuery(
    string? IdpSessionToken,
    string? ClientId,
    string? AuthorizationRequestHandle) : IRequest<ErrorOr<DelegationConsentStateResult>>;

/// <summary>The page's state, or that the page must send the person to sign in (401).</summary>
/// <remarks>
/// "Sign in first" is a 401 with the transport code, which no catalog error can carry; the
/// handler decides and the API layer answers, as for the organization step.
/// </remarks>
public sealed record DelegationConsentStateResult(bool SignInRequired, DelegationConsentState? State)
{
    public static readonly DelegationConsentStateResult SignIn = new(true, null);
}

/// <param name="ProgramOrigin">
/// The origin of the redirect URI the program signs in through: the only name of the program IAM
/// can vouch for, since only the platform administrator registers it.
/// </param>
/// <param name="ApplicationName">The name of the application the program signs in to.</param>
/// <param name="Email">
/// The address of the account the single sign-on session belongs to: the one the agreement is
/// for. The page shows it, and not the accounts app's own session, which may belong to someone else.
/// </param>
/// <param name="Applications">
/// The applications the program can act in for this person now. Applications opened to it later
/// are included without asking again (owner decision Q9 (a)); the page says so.
/// </param>
public sealed record DelegationConsentState(
    string ProgramOrigin,
    string ApplicationName,
    string Email,
    IReadOnlyList<DelegationConsentTarget> Applications);

/// <summary>An application the program can act in.</summary>
public sealed record DelegationConsentTarget(string Code, string Name);
