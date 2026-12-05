using Auth.Application.Interfaces;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Authentication.DelegationConsents;

/// <summary>Answers what the consent page shows. Reads only.</summary>
public class GetDelegationConsentQueryHandler
    : IRequestHandler<GetDelegationConsentQuery, ErrorOr<DelegationConsentStateResult>>
{
    private readonly DelegationConsentPage _page;
    private readonly IApplicationDelegationGrantRepository _delegationGrants;

    public GetDelegationConsentQueryHandler(
        DelegationConsentPage page,
        IApplicationDelegationGrantRepository delegationGrants)
    {
        _page = page;
        _delegationGrants = delegationGrants;
    }

    public async Task<ErrorOr<DelegationConsentStateResult>> Handle(
        GetDelegationConsentQuery request,
        CancellationToken cancellationToken)
    {
        // A query: reading the session writes nothing, not even the end of one found idle (OI-154).
        var subject = await _page.ResolveAsync(
            request.IdpSessionToken, request.ClientId, request.AuthorizationRequestHandle,
            IdpSessionReadMode.Inspect, cancellationToken);
        if (subject is null)
        {
            return DelegationConsentStateResult.SignIn;
        }

        var targets = await _delegationGrants.ListTargetsForUserAsync(
            subject.Application.Id, subject.User.Id, cancellationToken);

        return new DelegationConsentStateResult(
            SignInRequired: false,
            new DelegationConsentState(
                subject.Origin.Value,
                subject.Application.Name,
                subject.User.Email.Value,
                targets.Select(target => new DelegationConsentTarget(target.Code, target.Name)).ToList()));
    }
}
