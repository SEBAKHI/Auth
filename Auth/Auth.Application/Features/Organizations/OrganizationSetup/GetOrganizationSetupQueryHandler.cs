using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Options;

namespace Auth.Application.Features.Organizations.OrganizationSetup;

/// <summary>
/// Answers what the organization-creation page may offer. Reads only.
/// </summary>
public class GetOrganizationSetupQueryHandler
    : IRequestHandler<GetOrganizationSetupQuery, ErrorOr<OrganizationSetupStateResult>>
{
    private readonly OrganizationSetupSession _setupSession;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly OrganizationSettings _settings;

    public GetOrganizationSetupQueryHandler(
        OrganizationSetupSession setupSession,
        IOrganizationRepository organizationRepository,
        IOptionsSnapshot<OrganizationSettings> settings)
    {
        _setupSession = setupSession;
        _organizationRepository = organizationRepository;
        _settings = settings.Value;
    }

    public async Task<ErrorOr<OrganizationSetupStateResult>> Handle(
        GetOrganizationSetupQuery request,
        CancellationToken cancellationToken)
    {
        // A query: reading the session writes nothing, not even the end of one
        // found idle (OI-154). The step that follows uses it.
        var signIn = await _setupSession.ResolveSignInAsync(
            request.IdpSessionToken, request.ClientId, request.AuthorizationRequestHandle,
            IdpSessionReadMode.Inspect, cancellationToken);
        if (signIn is null)
        {
            return OrganizationSetupStateResult.SignIn;
        }

        var context = await _setupSession.ResolveContextAsync(request.ClientId, cancellationToken);
        if (context.IsError)
        {
            return context.Errors;
        }

        // The application's demands on the session (OI-301), before anything about the
        // person is answered: a session authorize would send back to sign in learns
        // neither the email nor the organizations.
        if (!await _setupSession.MeetsApplicationDemandsAsync(signIn, context.Value.Application, cancellationToken))
        {
            return OrganizationSetupStateResult.SignIn;
        }

        var user = signIn.User;

        var limit = _settings.MaxSelfServiceOrganizationsPerUser;

        // An unproven address can do nothing here until it is confirmed: say so,
        // offer nothing that the step would refuse, and let the page send the
        // user to confirm it (an account an administrator created can arrive signed
        // in and unconfirmed through a provider whose address is not the account's).
        if (!user.EmailConfirmed)
        {
            return new OrganizationSetupStateResult(
                SignInRequired: false,
                new OrganizationSetupState(false, limit, [], user.Email.Value, EmailConfirmed: false));
        }

        var owned = await _organizationRepository.CountSelfServiceOwnedAsync(user.Id, cancellationToken);

        var candidates = await _organizationRepository.GetOrganizationSetupCandidatesAsync(
            user.Id, context.Value.Application.Id, context.Value.CreatorRoleId, cancellationToken);

        return new OrganizationSetupStateResult(
            SignInRequired: false,
            new OrganizationSetupState(
                CanCreate: owned < limit,
                Limit: limit,
                OwnedOrganizations: candidates
                    .Select(candidate => new OrganizationSetupOption(candidate.Id, candidate.Name))
                    .ToList(),
                Email: user.Email.Value,
                EmailConfirmed: true));
    }
}
