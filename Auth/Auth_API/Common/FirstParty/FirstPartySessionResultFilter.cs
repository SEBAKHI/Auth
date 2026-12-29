using System.Collections.Frozen;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Interfaces;
using Auth.Shared.Http.ErrorContract;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Auth_API.Common.FirstParty;

/// <summary>
/// Marks an action that hands a browser a session — every sign-in exit and the
/// refresh. Its result passes through <see cref="FirstPartySessionResultFilter"/>,
/// the one place that writes the session's cookies.
/// FirstPartySignInExitCoverageTests fails when an action that returns a
/// <see cref="LoginResponse"/> or a <see cref="TokenResponse"/> lacks it.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class IssuesFirstPartySessionAttribute() : TypeFilterAttribute(typeof(FirstPartySessionResultFilter));

/// <summary>
/// Delivers a session's credentials. The handlers only return tokens; how they
/// reach the browser is decided here, at the HTTP boundary, per request:
/// <list type="number">
/// <item>The SSO session token always goes into the <c>auth_idp</c> cookie, and beside it the
/// rate-limit identity the handler minted, a sign-in's or a refresh's (OI-326 PR D).</item>
/// <item>Cookie delivery on and the Origin a listed first-party app: the refresh
/// token goes into that app's HttpOnly cookie, and the body carries
/// <see cref="FirstPartyRefreshCookie.Sentinel"/> in its place.</item>
/// <item>Cookie delivery off but the token came from the cookie (the switch was
/// just turned off): the body carries the real token and the cookie is expired in
/// the same response. That is the rollback, and it signs no one out.</item>
/// <item>Anything else — a server client, Postman, an unlisted origin: the body is
/// untouched.</item>
/// </list>
/// A final refusal of a token that came from the cookie expires the cookie.
/// <para>
/// "Stay signed in" (OI-154) decides only how long the two cookies live: with it,
/// their lifetimes; without it, the browser session. A sign-in follows the IdP
/// session it minted; a refresh follows the IdP session the request presents. And
/// a sign-in that replaces this browser's IdP session ends the one it replaces.
/// </para>
/// </summary>
/// <remarks>
/// The two reads of the IdP session cookie (<see cref="IIdpSessionReader"/>,
/// <see cref="ICredentialRevocationService"/>) are made here, at the HTTP boundary,
/// because this is the one place every sign-in exit passes through and the only
/// one that sees the cookie the browser brought beside the one it is given.
/// Threading the old cookie through the six sign-in commands instead was the
/// rejected alternative: six signatures for one boundary concern, and a seventh
/// exit that forgets it would leave the replaced session alive.
/// </remarks>
public sealed class FirstPartySessionResultFilter(
    IFirstPartyOriginResolver originResolver,
    IOptionsSnapshot<IdentityProviderSettings> idpSettings,
    IIdpSessionReader idpSessionReader,
    ICredentialRevocationService credentialRevocation,
    IConfiguration configuration,
    ILogger<FirstPartySessionResultFilter> logger,
    TimeProvider clock) : IAsyncResultFilter
{
    /// <summary>
    /// The refusals after which the presented refresh token can never work again.
    /// The same list the browser client keeps (<c>FINAL_REFRESH_REJECTIONS</c> in
    /// Auth_UI/packages/api/src/client.ts): on those, it forgets the session; here,
    /// the cookie that carried the dead token goes with it. Anything else — a rate
    /// limit, an outage, an inactive application — keeps the cookie. The SDK's token
    /// refresh keeps a copy, which a test holds equal to this one.
    /// </summary>
    public static readonly FrozenSet<string> FinalRefreshRejections = new[]
    {
        "Auth.TokenRevoked",
        "Auth.RefreshTokenRevoked",
        "Auth.RefreshTokenNotFound",
        "Auth.RefreshTokenExpired",
        "User.NotFound",
        "User.AccountLocked",
        "User.AccountLockedUntil",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <inheritdoc />
    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        var httpContext = context.HttpContext;
        var credential = FirstPartySessionContext.GetCredential(httpContext);

        if (context.Result is ObjectResult { Value: ISessionIssuingResponse issued } result &&
            (result.StatusCode ?? StatusCodes.Status200OK) is >= 200 and < 300)
        {
            await DeliverAsync(httpContext, result, issued, credential);
        }
        else if (credential is { Channel: RefreshCredentialChannel.Cookie, App: { } app } &&
                 httpContext.Items.TryGetValue(ProblemItems.Code, out var code) &&
                 code is string problemCode &&
                 FinalRefreshRejections.Contains(problemCode))
        {
            FirstPartyRefreshCookie.Delete(httpContext.Response, app);
        }

        await next();
    }

    private async Task DeliverAsync(
        HttpContext httpContext,
        ObjectResult result,
        ISessionIssuingResponse issued,
        RefreshCredential? credential)
    {
        var settings = idpSettings.Value;
        IdpSessionCookie.Apply(
            httpContext.Response, issued.IssuedIdpSessionToken, issued.IssuedSessionIsPersistent == true, settings);

        // Beside it, the rate-limit identity of the live session the handler minted it for (OI-326 PR D):
        // a sign-in's new session, or the session a refresh confirmed. The two hosts count its person on
        // their own buckets where no bearer token reaches.
        if (issued.IssuedRateLimitIdentity is { } identity)
        {
            RateLimitIdentityCookie.Apply(httpContext.Response, identity, clock);
        }

        await EndReplacedIdpSessionAsync(httpContext, issued, settings);

        // A sign-in waiting on its second factor issues nothing yet.
        if (issued.IssuedTokens is not { } tokens)
        {
            return;
        }

        var app = credential?.App ?? originResolver.Resolve(httpContext.Request);

        if (settings.SpaRefreshCookieEnabled && app is not null)
        {
            var persistent = issued.IssuedSessionIsPersistent
                ?? await PresentedIdpSessionIsPersistentAsync(httpContext.Request, settings, issued.IssuedToUserId);
            FirstPartyRefreshCookie.Apply(
                httpContext.Response, app, tokens.RefreshToken, tokens.RefreshExpiresIn, persistent);
            result.Value = issued.WithRefreshToken(FirstPartyRefreshCookie.Sentinel);

            if (credential is { Channel: RefreshCredentialChannel.Body })
            {
                logger.LogWarning(
                    "SpaRefresh.LegacyBodyMigrated: a refresh token stored by a first-party app moved from the body to its cookie. Origin: {Origin}",
                    app.Origin);
            }

            return;
        }

        if (credential is { Channel: RefreshCredentialChannel.Cookie, App: { } cookieApp })
        {
            // Cookie delivery was switched off: the real token goes back to the body
            // (it already is there) and the cookie that carried it is expired.
            FirstPartyRefreshCookie.Delete(httpContext.Response, cookieApp);
            return;
        }

        if (app is null && IsCorsOrigin(httpContext.Request.Headers[HeaderNames.Origin].ToString()))
        {
            // A browser page that may read this response and is not one of the
            // platform's apps received a refresh token in the body. Counted, so the
            // optional follow-up that closes this can be scheduled when it is zero.
            logger.LogWarning(
                "SpaRefresh.BodyTokenToCorsOrigin: a refresh token was returned in the body to a CORS origin that is not first-party. Origin: {Origin}",
                httpContext.Request.Headers[HeaderNames.Origin].ToString());
        }
    }

    /// <summary>
    /// Ends the IdP session this browser held before the sign-in that just
    /// completed here (OI-154): same person or another, with "Stay signed in" or
    /// without. Its row would otherwise stay valid for the rest of its lifetime
    /// with no browser holding it. A refresh, and a sign-in still waiting on its
    /// second factor, end nothing.
    /// </summary>
    /// <remarks>
    /// The same person's refresh chains born from the replaced session move onto
    /// the new one first, so they keep counting as its use and the platform app's
    /// own sign-in survives. Another person's end at once with single logout on
    /// (OI-155); with it off, the platform app's own end with the old session at
    /// their next refresh and an application's stay (D-74-1 (c)).
    /// A sign-in whose own IdP session could not be minted (best effort) still
    /// ends the presented one and expires its cookie: the browser then has no SSO
    /// session, rather than the previous person's, for the next application to
    /// sign in from. Best effort itself: the person is already signed in, so a
    /// failure here is a warning, never a failed sign-in. It runs without the
    /// request's cancellation so a client that leaves does not leave the old
    /// session alive.
    /// </remarks>
    private async Task EndReplacedIdpSessionAsync(
        HttpContext httpContext, ISessionIssuingResponse issued, IdentityProviderSettings settings)
    {
        if (issued.IssuedSessionIsPersistent is null ||
            issued.IssuedTokens is null ||
            IdpSessionCookie.Read(httpContext.Request, settings) is not { } previous ||
            string.Equals(previous, issued.IssuedIdpSessionToken, StringComparison.Ordinal))
        {
            return;
        }

        if (string.IsNullOrEmpty(issued.IssuedIdpSessionToken))
        {
            IdpSessionCookie.Delete(httpContext.Response, settings);
        }

        try
        {
            await credentialRevocation.ReplaceIdpSessionAsync(
                previous, issued.IssuedToUserId, issued.IssuedIdpSessionId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "IdpSession.ReplacedNotEnded: a sign-in replaced this browser's IdP session, but ending the previous one failed");
        }
    }

    /// <summary>
    /// Whether a refresh's cookie may outlive the browser: only when the same
    /// request presents a live IdP session that is persistent and belongs to the
    /// user the refresh was issued to (OI-154). Another person's «Stay signed in»
    /// on the same browser never keeps this person's sign-in. Recording no use:
    /// asking how long a cookie lives is not a sign-in. A read that fails answers
    /// no, and the person signs in again after closing the browser; no one is
    /// locked out by it.
    /// </summary>
    private async Task<bool> PresentedIdpSessionIsPersistentAsync(
        HttpRequest request, IdentityProviderSettings settings, Guid? userId)
    {
        if (userId is not { } refreshedUserId)
        {
            return false;
        }

        try
        {
            var session = await idpSessionReader.FindLiveAsync(
                IdpSessionCookie.Read(request, settings), IdpSessionReadMode.Check, request.HttpContext.RequestAborted);
            return session is { IsPersistent: true } && session.UserId == refreshedUserId;
        }
        catch (OperationCanceledException) when (request.HttpContext.RequestAborted.IsCancellationRequested)
        {
            // The client left: nothing to warn about, and no cookie reaches it anyway.
            return false;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "IdpSession.PersistenceUnread: the refresh cookie is written as a browser-session cookie because the IdP session could not be read");
            return false;
        }
    }

    private bool IsCorsOrigin(string origin)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            return false;
        }

        var normalized = origin.Trim().TrimEnd('/');
        return configuration.GetSection("Cors:AllowedOrigins").GetChildren()
            .Select(child => child.Value?.Trim().TrimEnd('/'))
            .Any(allowed => string.Equals(allowed, normalized, StringComparison.OrdinalIgnoreCase));
    }
}
