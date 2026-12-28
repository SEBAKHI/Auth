using Auth.Application.DTOs;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Authentication.RefreshToken;

/// <summary>
/// Command to refresh an access token using a refresh token.
/// </summary>
/// <param name="RefreshToken">The presented refresh token.</param>
/// <param name="IpAddress">The caller's address, for logging and the new token row.</param>
/// <param name="UserAgent">The caller's user agent.</param>
/// <param name="ReplayGraceEligible">
/// True only when the token came from the first-party refresh cookie, which no
/// script can read. Such a token, presented again within the replay grace window
/// right after its rotation, is answered once more instead of being treated as
/// theft: the browser cannot tell that a rotation response was lost. A token sent
/// in a request body is never eligible.
/// </param>
/// <param name="ClientId">
/// The <c>client_id</c> sent with the OAuth token endpoint's refresh grant; null
/// when it carried none, and always null from the first-party refresh endpoint.
/// When present it must name the application the token was issued to (RFC 6749
/// §6), or the request is refused before the token is touched. A match is also
/// what makes an application's token eligible for the application replay grace.
/// </param>
/// <param name="ClientAssertionType">
/// The <c>client_assertion_type</c> of a server-side application authenticating with its sign-in
/// key (<c>private_key_jwt</c>, OI-171); always null from the first-party refresh endpoint.
/// </param>
/// <param name="ClientAssertion">
/// The signed <c>client_assertion</c>. A token bound to its application's key is refused without
/// it, before anything is revoked, rotated or counted as reuse.
/// </param>
/// <param name="Resource">
/// The RFC 8707 <c>resource</c> sent with the OAuth token endpoint's refresh grant (OI-293 P1), or
/// null; always null from the first-party refresh endpoint. When present for an application that
/// has a resource address, it must equal that address, or the refresh is refused with the
/// presented token neither rotated nor revoked.
/// </param>
/// <param name="ResourceRepeated">Whether the request carried <c>resource</c> more than once.</param>
/// <param name="IssuesRateLimitIdentity">
/// True only from the first-party refresh endpoint, whose answer writes the browser's cookies: a refresh that
/// confirmed its IdP session live then gives back that session's rate-limit identity (OI-326 PR D). The
/// OAuth token endpoint's refresh grant never asks: no cookie is written there, so an identity would be
/// signed and dropped.
/// </param>
/// <param name="RenewalId">
/// The browser's name for this renewal (S14): the same id until it has stored an answer. The renewal
/// asked again, because its answer never arrived, is given the token it was answered with. Set only for a
/// token from the first-party refresh cookie; null leaves every refresh as it was.
/// </param>
public record RefreshTokenCommand(
    string RefreshToken,
    string? IpAddress,
    string? UserAgent,
    bool ReplayGraceEligible = false,
    string? ClientId = null,
    string? ClientAssertionType = null,
    string? ClientAssertion = null,
    string? Resource = null,
    bool ResourceRepeated = false,
    bool IssuesRateLimitIdentity = false,
    Guid? RenewalId = null) : IRequest<ErrorOr<TokenResponse>>;
