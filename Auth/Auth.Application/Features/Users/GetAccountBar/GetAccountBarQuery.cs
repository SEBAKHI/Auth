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
/// none, or one that did not verify or has expired.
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
/// The rate-limit identity to give back (OI-326 PR D): the live session's, when the request's names no
/// one or someone else; null otherwise. The API writes it beside the bar's content, which never carries it.
/// </param>
public sealed record AccountBarResult(bool SignInRequired, AccountBarDto? Account, RateLimitIdentityGrant? RateLimitIdentity = null)
{
    public static readonly AccountBarResult SignIn = new(true, null);
}
