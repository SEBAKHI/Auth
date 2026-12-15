using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Auth.Application.Features.Authentication.DelegationConsents;

/// <summary>
/// Keeps the person's agreement for the application and the program address of the request the
/// page serves (OI-293 P5). Agreeing twice writes and audits nothing more.
/// </summary>
/// <remarks>
/// Who, which application and which address come only from <see cref="DelegationConsentPage"/>:
/// the single sign-on session and the stored request. The page then resumes the request, and
/// authorize finds the row.
/// </remarks>
public class GrantDelegationConsentCommandHandler
    : IRequestHandler<GrantDelegationConsentCommand, ErrorOr<GrantDelegationConsentResult>>
{
    private readonly DelegationConsentPage _page;
    private readonly IDelegationConsentRepository _consents;
    private readonly IPublisher _publisher;
    private readonly TimeProvider _clock;
    private readonly ISignInAllowance _signInAllowance;
    private readonly ILogger<GrantDelegationConsentCommandHandler> _logger;

    public GrantDelegationConsentCommandHandler(
        DelegationConsentPage page,
        IDelegationConsentRepository consents,
        IPublisher publisher,
        TimeProvider clock,
        ISignInAllowance signInAllowance,
        ILogger<GrantDelegationConsentCommandHandler> logger)
    {
        _page = page;
        _consents = consents;
        _publisher = publisher;
        _clock = clock;
        _signInAllowance = signInAllowance;
        _logger = logger;
    }

    public async Task<ErrorOr<GrantDelegationConsentResult>> Handle(
        GrantDelegationConsentCommand request,
        CancellationToken cancellationToken)
    {
        // A step: a session found idle is ended, and nothing is written for it (OI-154).
        var subject = await _page.ResolveAsync(
            request.IdpSessionToken, request.ClientId, request.AuthorizationRequestHandle,
            IdpSessionReadMode.Check, cancellationToken);
        if (subject is null)
        {
            return GrantDelegationConsentResult.SignIn;
        }

        var grantedAt = _clock.GetUtcNow();
        var consent = DelegationConsent.Create(
            subject.User.Id, subject.Application.Id, subject.Origin, grantedAt.UtcDateTime);
        if (consent.IsError)
        {
            return consent.Errors;
        }

        // Granted, now or before: the request gives its place in the sign-in allowance back
        // (OI-326 B1, E4), naming the person its single sign-on session proved.
        _signInAllowance.SecretAccepted(SignInProof.Account(subject.User.Id));

        if (!await _consents.TryAddAsync(consent.Value, cancellationToken))
        {
            return GrantDelegationConsentResult.Granted;
        }

        _logger.LogInformation(
            "User {UserId} agreed that application {ApplicationId} acts for them through {RedirectOrigin}",
            subject.User.Id, subject.Application.Id, subject.Origin.Value);

        // Stored: a client gone now must not cancel the audit of it.
        await _publisher.Publish(
            new DelegationConsentGrantedEvent(
                Guid.NewGuid(),
                subject.User.Id,
                subject.Application.Id,
                subject.ActorCode,
                subject.Origin.Value,
                request.IpAddress,
                grantedAt),
            CancellationToken.None);

        return GrantDelegationConsentResult.Granted;
    }
}
