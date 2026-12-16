using Auth.Application.DTOs;
using Auth.Application.Features.Users.GetMyApplications;
using Auth.Application.Interfaces;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Auth.Application.Features.Users.GetAccountBar;

/// <summary>
/// Handler for <see cref="GetAccountBarQuery"/>.
/// </summary>
/// <remarks>
/// The person is the one the IdP session cookie names, not the accounts app's bearer token:
/// the bar is drawn inside a linked application, where the person may never have opened the
/// accounts app, and a session of that app inside a frame would race the rotation of its
/// refresh token with the app's own tabs. It is also the session the application's next
/// sign-in will meet, so the bar shows whoever that sign-in would be.
/// <para>
/// The session is read in <see cref="IdpSessionReadMode.Inspect"/> mode: drawing the bar is
/// not using the session. A read that recorded a use would let any page of any linked
/// application keep an idle single sign-on session alive forever, just by being open.
/// </para>
/// </remarks>
public class GetAccountBarQueryHandler : IRequestHandler<GetAccountBarQuery, ErrorOr<AccountBarResult>>
{
    private readonly IIdpSessionReader _idpSessionReader;
    private readonly IUserRepository _userRepository;
    private readonly MyApplicationsList _applications;
    private readonly IImageUrlComposer _imageUrlComposer;
    private readonly IJwtTokenService _tokens;
    private readonly ILogger<GetAccountBarQueryHandler> _logger;

    public GetAccountBarQueryHandler(
        IIdpSessionReader idpSessionReader,
        IUserRepository userRepository,
        MyApplicationsList applications,
        IImageUrlComposer imageUrlComposer,
        IJwtTokenService tokens,
        ILogger<GetAccountBarQueryHandler> logger)
    {
        _idpSessionReader = idpSessionReader;
        _userRepository = userRepository;
        _applications = applications;
        _imageUrlComposer = imageUrlComposer;
        _tokens = tokens;
        _logger = logger;
    }

    public async Task<ErrorOr<AccountBarResult>> Handle(GetAccountBarQuery request, CancellationToken cancellationToken)
    {
        var session = await _idpSessionReader.FindLiveAsync(
            request.IdpSessionToken, IdpSessionReadMode.Inspect, cancellationToken);
        if (session is null)
        {
            return AccountBarResult.SignIn;
        }

        // The rule the authorize endpoint applies before it trusts the session: an account
        // that may no longer sign in (locked, disabled, deleted) is not shown as signed in.
        var user = await _userRepository.GetByIdAsync(session.UserId, cancellationToken);
        if (user is null || !user.CanRenewCredentials())
        {
            return AccountBarResult.SignIn;
        }

        var applications = await _applications.ForUserAsync(user.Id, cancellationToken);

        // The rate-limit identity (OI-326 PR D). With none, or one that did not verify (expired among them),
        // the live session's goes back: the one read that gives a browser its identity without a sign-in or a
        // renewal. One that names the session's person needs nothing. One that names someone else is expired
        // and nothing is signed in its place (review of #231): re-signing it would let a holder of many
        // accounts force a signature per read. Signing changes nothing stored.
        var presented = request.RateLimitIdentityPerson;

        return new AccountBarResult(false, new AccountBarDto
        {
            Name = user.NameToShow,
            Email = user.Email.Value,
            ProfileImageUrl = _imageUrlComposer.Compose(user.ProfileImageUrl),
            PreferredLanguage = user.PreferredLanguage,
            Theme = user.Theme,
            Applications = applications
        },
        RateLimitIdentity: presented is null
            ? RateLimitIdentityGrant.For(_tokens, _logger, session.UserId, session.ExpiresAt, session.IsPersistent)
            : null,
        ExpiresRateLimitIdentity: presented is not null && !RateLimitIdentityGrant.Names(presented, session.UserId));
    }
}
