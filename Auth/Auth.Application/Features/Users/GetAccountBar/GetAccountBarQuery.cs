using Auth.Application.DTOs;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.GetAccountBar;

/// <summary>
/// What the account bar of a linked application shows (owner decisions of 2026-11-02): the
/// person the browser's single sign-on session belongs to, and the applications they can open.
/// </summary>
/// <param name="IdpSessionToken">The plain IdP session cookie value, if present.</param>
/// <param name="RateLimitIdentityPerson">
/// The person the request's rate-limit identity names, already verified (OI-326 PR D); null when it has
/// none, or one that did not verify or has expired. Only the API mints an identity, always for a user id.
/// </param>
public record GetAccountBarQuery(string? IdpSessionToken, string? RateLimitIdentityPerson = null) : IRequest<ErrorOr<AccountBarResult>>;

/// <summary>
/// The bar's content, or that the browser has no usable single sign-on session (the bar then
/// offers Sign in).
/// </summary>
/// <remarks>
/// "No session" is a 401 with the transport code, which no catalog error can carry; the
/// handler decides and the API layer answers, as for the organization-setup state.
/// </remarks>
/// <param name="RateLimitIdentity">
/// The rate-limit identity to give back (OI-326 PR D): the live session's, when the request presented
/// none, or one that did not verify (expired among them); null otherwise. The API writes it beside the
/// bar's content, which never carries it.
/// </param>
/// <param name="ExpiresRateLimitIdentity">
/// True when the request's identity verified but names someone other than the live session's person: the
/// API expires it, and nothing is signed in its place (review of #231). Every legitimate change of person
/// goes through a sign-in exit, which writes the new person's identity, so this one is stale or deliberate.
/// The next read carries none, and counts as a visitor's until the session's identity comes back.
/// </param>
public sealed record AccountBarResult(
    bool SignInRequired,
    AccountBarDto? Account,
    RateLimitIdentityGrant? RateLimitIdentity = null,
    bool ExpiresRateLimitIdentity = false)
{
    public static readonly AccountBarResult SignIn = new(true, null);
}
