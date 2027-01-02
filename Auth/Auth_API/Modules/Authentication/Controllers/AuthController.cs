using Auth_API.Common.Filters;
using System.Security.Claims;
using Asp.Versioning;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Authorize;
using Auth.Application.Features.Authentication.ClientCredentials;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Authentication.DelegationConsents;
using Auth.Application.Features.Authentication.EndSession;
using Auth.Application.Features.Authentication.ChangePassword;
using Auth.Application.Features.Authentication.CompleteRegistration;
using Auth.Application.Features.AccountDeletion.ConfirmPublicDeletion;
using Auth.Application.Features.AccountDeletion.PublicRequestDeletion;
using Auth.Application.Features.AccountDeletion.RecoverAccount;
using Auth.Application.Features.AccountDeletion.RecoverAccountExternal;
using Auth.Application.Features.AccountDeletion.RecoverAccountWithEmailCode;
using Auth.Application.Features.Authentication.RemovePassword;
using Auth.Application.Features.Authentication.RequestPasswordSetupLink;
using Auth.Application.Features.Authentication.SignInWithEmailCode;
using Auth.Application.Features.Authentication.SignInWithNewPassword;
using Auth.Application.Features.Authentication.StartEmailCodeSignIn;
using Auth.Application.Features.Authentication.VerifyEmailCodeSignIn;
using Auth.Application.Features.Authentication.ForgetKnownDevice;
using Auth.Application.Features.Authentication.ForgotPassword;
using Auth.Application.Features.Authentication.GetKnownDevices;
using Auth.Application.Features.Authentication.GetLoginHistory;
using Auth.Application.Features.Authentication.GetOidcUserInfo;
using Auth.Application.Features.Authentication.Login;
using Auth.Application.Features.Authentication.Logout;
using Auth.Application.Features.Authentication.LogoutWithIdpSessionCookie;
using Auth.Application.Features.Authentication.LogoutWithRefreshCookie;
using Auth.Application.Features.Authentication.ExchangeGoogleCode;
using Auth.Application.Features.Authentication.ExternalLogin;
using Auth.Application.Features.Authentication.TokenExchange;
using Auth.Application.Features.Authentication.RefreshToken;
using Auth.Application.Features.Authentication.ResendEmailVerification;
using Auth.Application.Features.Authentication.ResetPassword;
using Auth.Application.Features.Authentication.RevokeToken;
using Auth.Application.Features.Authentication.SendEmailVerification;
using Auth.Application.Features.Authentication.ServerSignOut;
using Auth.Application.Features.Authentication.StartRegistration;
using Auth.Application.Features.Authentication.TerminateAllSessions;
using Auth.Application.Features.Authentication.TerminateSession;
using Auth.Application.Features.Authentication.VerifyEmail;
using Auth.Application.Features.Authentication.VerifyRegistration;
using Auth.Application.Features.Users.GetAccountBar;
using Auth_API.Modules.Authentication.Contracts;
using Auth_API.Common.RateLimiting;
using Auth.Application.Features.Authentication.GetUserSessions;
using Auth.Application.Features.Organizations.OrganizationSetup;
using Auth.Application.DTOs;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Shared.Http;
using Auth.Shared.Http.ErrorContract;
using Auth.Shared.RateLimiting;
using MediatR;
using Auth_API.Common;
using Auth_API.Common.Authentication;
using Auth_API.Common.Middleware;
using Auth_API.Common.Errors;
using Auth_API.Common.FirstParty;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Auth_API.Modules.Authentication.Controllers;

/// <summary>
/// Authentication endpoints for login, logout, and token management.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/[controller]")]
[Produces("application/json")]
public class AuthController : ApiController
{
    /// <summary>
    /// The RFC 8707 resource indicator, on authorize and on the token endpoint (OI-293 P1).
    /// </summary>
    private const string ResourceParameter = "resource";

    /// <summary>The token-exchange grant's target (RFC 8693 §2.1, OI-293), sent exactly once.</summary>
    private const string AudienceParameter = "audience";

    private readonly ISender _sender;
    private readonly IdentityProviderSettings _idpSettings;
    private readonly ILogger<AuthController> _logger;

    public AuthController(
        ISender sender,
        IOptionsSnapshot<IdentityProviderSettings> idpSettings,
        ILogger<AuthController> logger)
    {
        _sender = sender;
        _idpSettings = idpSettings.Value;
        _logger = logger;
    }

    /// <summary>
    /// Authenticates a user with email and password.
    /// </summary>
    /// <param name="request">Login credentials</param>
    /// <returns>JWT tokens and user information</returns>
    [HttpPost("login")]
    [StopsWithItsCaller("Its product is the answer, and a caller who leaves gives up the place in the Argon2id queue")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [PassedBotCheckExtendsAllowance]
    [RequireFirstPartyOrigin]
    [IssuesFirstPartySession]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        var command = new LoginCommand(
            request.Email,
            request.Password,
            GetClientIpAddress(),
            GetUserAgent(),
            GetDeviceId(request.DeviceId),
            request.StaySignedIn,
            request.BotToken);

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            response => Ok(response),
            errors => Problem(errors));
    }

    /// <summary>
    /// Step 1 of verify-first self-registration: takes an email address, mails
    /// a code to it, and creates nothing. Answers the same shape for every
    /// address, whether it is free, already an account, or reserved.
    /// </summary>
    /// <param name="request">The address and, optionally, the site language.</param>
    /// <returns>The opaque handle for the next steps, the masked address, and when the code expires.</returns>
    [HttpPost("registration/start")]
    [AllowAnonymous]
    // The one request of a sign-up that produces a message, so it stays on the
    // sign-up budget: one "register" permit per registration, as before.
    [EnableRateLimiting("register")]
    // 200, not 201: nothing was created.
    [ProducesResponseType(typeof(StartRegistrationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    // Registration:AllowSelfRegistration closed — User.SelfRegistrationClosed;
    // Email:Enabled off — User.EmailCodeSignInUnavailable, as for email-code/start.
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> StartRegistration([FromBody] StartRegistrationRequest request, CancellationToken cancellationToken)
    {
        var command = new StartRegistrationCommand(
            request.Email,
            request.PreferredLanguage,
            GetClientIpAddress(),
            GetUserAgent(),
            request.BotToken);

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            response => Ok(response),
            errors => Problem(errors));
    }

    /// <summary>
    /// Step 2 of verify-first self-registration: checks the code against the
    /// pending row and consumes nothing. The same code is presented again at
    /// completion, which is the step that consumes it.
    /// </summary>
    /// <param name="request">The handle from step 1 and the six-digit code.</param>
    [HttpPost("registration/verify")]
    [AllowAnonymous]
    // The follow-up budget, not the sign-up one: this step sends no message, and
    // every sign-up makes two of these (a check and a completion) per start.
    [EnableRateLimiting("registration-followup")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    // EmailVerification.InvalidOtpFormat | InvalidOrExpiredOtp | TooManyAttempts
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> VerifyRegistration([FromBody] VerifyRegistrationRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new VerifyRegistrationCommand(request.PendingId, request.Otp), cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Step 3 of verify-first self-registration: creates the account for the
    /// address the code proved, consumes the code, and signs the new owner in.
    /// </summary>
    /// <param name="request">The handle, the code once more, the password and the name.</param>
    /// <returns>The same session a sign-in issues.</returns>
    [HttpPost("registration/complete")]
    [AllowAnonymous]
    [EnableRateLimiting("registration-followup")]
    [RequireFirstPartyOrigin]
    [IssuesFirstPartySession]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    // Password policy, or EmailVerification.InvalidOtpFormat | InvalidOrExpiredOtp | TooManyAttempts.
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    // Registration:AllowSelfRegistration closed — User.SelfRegistrationClosed.
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    // User.DuplicateEmail: another door created the account first, or the address is reserved.
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> CompleteRegistration([FromBody] CompleteRegistrationRequest request, CancellationToken cancellationToken)
    {
        var command = new CompleteRegistrationCommand(
            request.PendingId,
            request.Otp,
            request.Password,
            request.FirstName,
            request.LastName,
            request.TimeZone,
            request.CreateOrganization,
            request.StaySignedIn,
            GetDeviceId(request.DeviceId),
            GetClientIpAddress(),
            GetUserAgent());

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            response => Ok(response),
            errors => Problem(errors));
    }

    /// <summary>
    /// Step 1 of a sign-in by emailed code (OI-215), which is also step 1 of a sign-up
    /// by code: takes an address and sends one message to it. Answers the same shape for
    /// every address; only the message, which the mailbox's holder reads, differs: a
    /// sign-in code to an account, a registration code to a free address while sign-up
    /// is open, a notice otherwise.
    /// </summary>
    /// <param name="request">The address and, optionally, the site language.</param>
    /// <returns>The opaque handle for the next steps, the masked address, and when the code expires.</returns>
    [HttpPost("email-code/start")]
    [AllowAnonymous]
    // One message per start: the sign-up budget, as for registration/start.
    [EnableRateLimiting("register")]
    [RequireFirstPartyOrigin]
    [ProducesResponseType(typeof(StartRegistrationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    // Email:Enabled off — User.EmailCodeSignInUnavailable.
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> StartEmailCodeSignIn([FromBody] StartEmailCodeSignInRequest request, CancellationToken cancellationToken)
    {
        var command = new StartEmailCodeSignInCommand(
            request.Email,
            request.PreferredLanguage,
            GetClientIpAddress(),
            GetUserAgent(),
            request.BotToken);

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            response => Ok(response),
            errors => Problem(errors));
    }

    /// <summary>
    /// Step 2 of a sign-in by emailed code (OI-215): checks the code without spending
    /// it and, after a match only, says what happens next — sign in, recover an account
    /// waiting for deletion, or complete a new account with the fields it needs.
    /// </summary>
    /// <param name="request">The handle from step 1 and the six-digit code.</param>
    [HttpPost("email-code/verify")]
    [AllowAnonymous]
    // The follow-up budget, as for registration/verify: this step sends nothing.
    [EnableRateLimiting("registration-followup")]
    [RequireFirstPartyOrigin]
    [ProducesResponseType(typeof(EmailCodeNextStep), StatusCodes.Status200OK)]
    // EmailVerification.InvalidOtpFormat | InvalidOrExpiredOtp | TooManyAttempts
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    // No account and sign-up closed — User.SelfRegistrationClosed.
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    // The account is being deleted for good — User.DuplicateEmail.
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> VerifyEmailCodeSignIn([FromBody] VerifyEmailCodeSignInRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(
            new VerifyEmailCodeSignInCommand(request.PendingId, request.Otp), cancellationToken);

        return result.Match<IActionResult>(
            response => Ok(response),
            errors => Problem(errors));
    }

    /// <summary>
    /// Step 3 of a sign-in by emailed code (OI-215): spends the code and signs in, or
    /// opens the second step, or — with no session — says what comes first: the
    /// password (an account with one that holds platform authority, or a sign-in that
    /// asked for full proof), the recovery of an account waiting for deletion, or the
    /// completion of a new account.
    /// </summary>
    /// <param name="request">The handle, the code, and the sign-in's options.</param>
    /// <returns>The same session a sign-in issues, a pending second step, or the next step.</returns>
    [HttpPost("email-code/sign-in")]
    [AllowAnonymous]
    // One sign-in, one permit, like the password sign-in.
    [EnableRateLimiting("login")]
    [RequireFirstPartyOrigin]
    [IssuesFirstPartySession]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> SignInWithEmailCode([FromBody] SignInWithEmailCodeRequest request, CancellationToken cancellationToken)
    {
        var command = new SignInWithEmailCodeCommand(
            request.PendingId,
            request.Otp,
            request.RequireFullProof,
            request.StaySignedIn,
            GetDeviceId(request.DeviceId),
            GetClientIpAddress(),
            GetUserAgent());

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            response => Ok(response),
            errors => Problem(errors));
    }

    /// <summary>
    /// Recovers an account waiting for deletion with the code of a sign-in by emailed
    /// code (OI-215): the third recovery entry, beside the password and the provider.
    /// Success cancels the deletion, restores the account and signs it in.
    /// </summary>
    [HttpPost("email-code/recover")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [RequireFirstPartyOrigin]
    [IssuesFirstPartySession]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> RecoverAccountWithEmailCode(
        [FromBody] RecoverAccountWithEmailCodeRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(
            new RecoverAccountWithEmailCodeCommand(
                request.PendingId,
                request.Otp,
                request.TwoFactorCode,
                request.RequireFullProof,
                GetClientIpAddress(),
                GetUserAgent(),
                GetDeviceId(request.DeviceId)),
            cancellationToken);

        return result.Match<IActionResult>(
            response => Ok(response),
            errors => Problem(errors));
    }

    /// <summary>
    /// Returns enabled external authentication providers for UI rendering.
    /// </summary>
    /// <returns>List of enabled providers with code, name, and icon URL</returns>
    [HttpGet("external-providers")]
    [AllowAnonymous]
    // Page rendering, not authentication: a read, named in AnonymousEndpointExemptions with no
    // policy of this process (Q4, OI-326 B2). The gateway still counts it on its own route.
    [ProducesResponseType(typeof(IReadOnlyList<ExternalAuthProviderResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetExternalProviders(
        [FromQuery] string? sortBy = null,
        [FromQuery] SortDirection sortDirection = SortDirection.Asc,
        CancellationToken cancellationToken = default)
    {
        var query = new GetExternalProvidersQuery(sortBy, sortDirection);
        var result = await _sender.Send(query, cancellationToken);

        return result.Match<IActionResult>(
            providers => Ok(providers),
            errors => Problem(errors));
    }

    /// <summary>
    /// Issues a single-use nonce for a provider sign-in that is about to start.
    /// </summary>
    /// <remarks>
    /// Called immediately before the provider's SDK is initialised. The plain
    /// value goes to the provider, which seals it into the signed ID token; the
    /// matching hash is stored in an HttpOnly cookie here. The sign-in then has to
    /// present a value this server issued to this browser, which a replayed token
    /// minted for someone else's browser cannot do.
    /// <para>
    /// POST, not GET: it hands out a fresh value and writes a cookie every time,
    /// and no cache anywhere may serve one browser's nonce to another.
    /// </para>
    /// </remarks>
    /// <returns>The plain nonce for the caller to pass to the provider.</returns>
    [HttpPost("external-nonce")]
    [AllowAnonymous]
    // Fetched by each Google or Apple click on the sign-in, sign-up and recovery
    // pages, before the person reaches the provider, so it is not a sign-in attempt.
    // The work is a random value and one keyed hash, with no database touched: named in
    // AnonymousEndpointExemptions with no policy of this process (Q4, OI-326 B2).
    // Each answer replaces the browser's nonce cookie, so another site's form must not be
    // able to call it: it would refuse a sign-in the person has under way.
    [RequireFirstPartyOrigin]
    [ProducesResponseType(typeof(ExternalNonceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> IssueExternalNonce(CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new IssueExternalNonceCommand(), cancellationToken);

        return result.Match<IActionResult>(
            issued =>
            {
                ExternalNonceCookie.Apply(Response, issued.CookieValue);
                Response.Headers.CacheControl = "no-store";
                return Ok(new ExternalNonceResponse(issued.Nonce));
            },
            errors => Problem(errors));
    }

    /// <summary>
    /// The page of each first-party app Google sends the person back to with the one-time
    /// code (<c>google-callback.html</c> in both apps). Every client's list of authorized
    /// redirect URIs at Google carries this path on each app's origin.
    /// </summary>
    public const string GoogleCallbackPath = "/google-callback.html";

    /// <summary>
    /// Exchanges the one-time code Google sent back to an app's callback page for the ID token,
    /// which the app then presents to <c>external-login</c> as before.
    /// </summary>
    /// <remarks>
    /// Returns the ID token only, never Google's access or refresh token, and signs nobody in:
    /// <c>external-login</c> validates the token (signature, audience, the server-issued nonce)
    /// exactly as when Google's own button handed it to the page. The callback address sent to
    /// Google is built here from the verified Origin (<c>&lt;origin&gt;/google-callback.html</c>),
    /// never read from the request, so a request without a listed first-party Origin is refused.
    /// <para>
    /// Its own rate limit, <c>external-code</c>: one Google sign-in spends one permit here and one
    /// on <c>login</c> at <c>external-login</c>, where it used to spend only the second.
    /// </para>
    /// </remarks>
    /// <param name="request">The code and the PKCE verifier.</param>
    /// <param name="originResolver">Resolves the Origin to the app it names.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The ID token.</returns>
    [HttpPost("external/google/code")]
    [AllowAnonymous]
    [EnableRateLimiting("external-code")]
    [RequireFirstPartyOrigin]
    [RequireFirstPartyAppOrigin]
    [ProducesResponseType(typeof(GoogleCodeExchangeResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> ExchangeGoogleCode(
        [FromBody] GoogleCodeExchangeRequest request,
        [FromServices] IFirstPartyOriginResolver originResolver,
        CancellationToken cancellationToken)
    {
        // The filter above refused every request this does not resolve; checked again so the
        // address can never be built from anything but a listed app's origin.
        if (originResolver.Resolve(Request) is not { } app)
        {
            return Problem([Auth.Domain.Errors.AuthErrors.FirstPartyOriginRequired]);
        }

        var result = await _sender.Send(
            new ExchangeGoogleCodeCommand(request.Code, request.CodeVerifier, app.Origin + GoogleCallbackPath),
            cancellationToken);

        return result.Match<IActionResult>(
            exchanged =>
            {
                Response.Headers.CacheControl = "no-store";
                return Ok(new GoogleCodeExchangeResponse(exchanged.IdToken));
            },
            errors => Problem(errors));
    }

    /// <summary>
    /// Authenticates a user via an external provider (e.g., Google).
    /// Creates a new account if the user doesn't exist, or logs in if they do.
    /// </summary>
    /// <param name="request">External provider token and details</param>
    /// <returns>JWT tokens and user information</returns>
    [HttpPost("external-login")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [RequireFirstPartyOrigin]
    [IssuesFirstPartySession]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ExternalLogin([FromBody] ExternalLoginRequest request, CancellationToken cancellationToken)
    {
        var command = new ExternalLoginCommand(
            request.Provider,
            request.IdToken,
            request.Nonce,
            request.CreateOrganization,
            GetClientIpAddress(),
            GetUserAgent(),
            DeviceId: GetDeviceId(request.DeviceId),
            AuthorizationCode: request.AuthorizationCode,
            GivenName: request.GivenName,
            FamilyName: request.FamilyName,
            NonceCookie: ExternalNonceCookie.Read(Request),
            StaySignedIn: request.StaySignedIn);

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            response =>
            {
                // A session or a two-step challenge: the nonce is spent. Every error keeps
                // the cookie, so the recovery page can resubmit the same token and nonce.
                ExternalNonceCookie.Clear(Response);
                return Ok(response);
            },
            errors => Problem(errors));
    }

    /// <summary>
    /// Refreshes an access token using a valid refresh token.
    /// </summary>
    /// <remarks>
    /// The token is read from the body when the body carries one — every non-browser
    /// client, and a session an older app bundle stored — and otherwise from the
    /// refresh cookie of the first-party app the Origin names. The platform's own
    /// apps send <c>{ "renewalId": "&lt;uuid&gt;" }</c>: their token lives in an HttpOnly cookie no script reads.
    /// </remarks>
    /// <param name="request">Refresh token, optional for the first-party apps.</param>
    /// <param name="credentialReader">Reads the token from the body or the cookie.</param>
    /// <returns>New JWT tokens</returns>
    [HttpPost("refresh")]
    [StopsWithItsCaller("Its product is the answer: a token that does not reach a caller who left")]
    [AllowAnonymous]
    // The refresh token's own endpoint, on the token endpoint's policy (OI-326 B2): a 256-bit
    // token, nothing guessed, many people's renewals from one server or office.
    [EnableRateLimiting("token")]
    // A browser's renewal counts on the person its rate-limit identity names (OI-326 PR D).
    [ReadsRateLimitIdentity]
    [IssuesFirstPartySession]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(TokenResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> RefreshToken(
        [FromBody] RefreshTokenRequest request,
        [FromServices] RefreshCredentialReader credentialReader,
        CancellationToken cancellationToken)
    {
        if (credentialReader.Read(HttpContext, request.RefreshToken) is not { } credential)
        {
            return Problem([Auth.Domain.Errors.AuthErrors.RefreshTokenNotFound]);
        }

        // The grace window and the named renewal exist for the cookie delivery. With the
        // switch off the cookie is still read (the rollback path) but earns neither: a
        // non-browser client can forge a listed Origin and the cookie header.
        var fromDeliveredCookie = credential.Channel == RefreshCredentialChannel.Cookie
            && _idpSettings.SpaRefreshCookieEnabled;

        var command = new RefreshTokenCommand(
            credential.Value,
            GetClientIpAddress(),
            GetUserAgent(),
            ReplayGraceEligible: fromDeliveredCookie,
            // This answer writes the browser's cookies, so a refresh that confirmed its session
            // gives back its rate-limit identity (OI-326 PR D).
            IssuesRateLimitIdentity: true,
            RenewalId: fromDeliveredCookie ? request.RenewalId : null);

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            response => Ok(response),
            errors => Problem(errors));
    }

    /// <summary>
    /// OAuth 2.0 authorization endpoint (authorization-code + PKCE).
    /// With a valid IdP session, 302s back to the registered redirect_uri with
    /// a one-time code; without one, 302s to the accounts login page. Unknown
    /// client_id or unregistered redirect_uri returns 400 without redirecting.
    /// </summary>
    [HttpGet("authorize")]
    [AllowAnonymous]
    // Linked applications on other sites send people here to sign in (OI-326 B3, row 475 (d)).
    [NavigableFromOtherSites]
    // No rate-limit policy (OI-326 PR E): a request that writes a pending request counts on its
    // network's ceiling of them (R1), and a code issued to a live session on its person's budget.
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status302Found)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Authorize(
        [FromQuery(Name = "response_type")] string? responseType,
        [FromQuery(Name = "client_id")] string? clientId,
        [FromQuery(Name = "redirect_uri")] string? redirectUri,
        [FromQuery(Name = "code_challenge")] string? codeChallenge,
        [FromQuery(Name = "code_challenge_method")] string? codeChallengeMethod,
        [FromQuery(Name = "state")] string? state,
        [FromQuery(Name = "prompt")] string? prompt,
        [FromQuery(Name = "max_age")] string? maxAge,
        [FromQuery(Name = "scope")] string? scope,
        [FromQuery(Name = "create_organization")] string? createOrganization,
        [FromQuery(Name = PresentationHintsQuery.UiLocales)] string? uiLocales,
        [FromQuery(Name = PresentationHintsQuery.UiTheme)] string? uiTheme,
        [FromQuery(Name = ResourceParameter)] string? resource,
        CancellationToken cancellationToken)
    {
        // The legacy returnTo, sent only while AuthorizationRequestHandlesEnabled
        // is off (OI-145): with it on, the accounts page carries a handle to the
        // stored request instead. Rebuilt from the CONFIGURED public origin, not
        // from Request.Host: behind the gateway the host is the internal
        // destination (e.g. identity.example.com), and the accounts app rejects a
        // returnTo whose origin is not the public auth origin — which would break
        // cold-start SSO. Falls back to the request host only where no proxy
        // exists (dev).
        var publicBaseUrl = _idpSettings.ResolvePublicBaseUrl($"{Request.Scheme}://{Request.Host}");
        var originalRequestUrl = $"{publicBaseUrl}{Request.Path}{Request.QueryString}";

        var command = new AuthorizeCommand(
            responseType,
            clientId,
            redirectUri,
            codeChallenge,
            codeChallengeMethod,
            state,
            IdpSessionCookie.Read(Request, _idpSettings),
            originalRequestUrl,
            GetClientIpAddress(),
            prompt,
            maxAge,
            StepUpCookie.Read(Request, _idpSettings),
            scope,
            // Model binding turns "create_organization=" into null, which would
            // read as "not asked". Present but empty is a value, and not "true".
            createOrganization ?? (Request.Query.ContainsKey("create_organization") ? string.Empty : null),
            GetUserAgent(),
            uiLocales,
            uiTheme,
            AppMfaCookie.Read(Request),
            resource,
            // Model binding keeps the first value only; a repeated resource must not pass as one.
            ResourceRepeated: Request.Query[ResourceParameter].Count > 1);

        var result = await _sender.Send(command, cancellationToken);

        return result.Match(AuthorizeRedirect, errors => Problem(errors));
    }

    /// <summary>
    /// Resumes a pending authorize request once an accounts page (sign-in,
    /// registration, organization creation) is done with it (OI-145). The page
    /// carries the client id and the handle the authorize redirect gave it; the
    /// request runs again from the stored values, through every check.
    /// </summary>
    /// <remarks>
    /// Anonymous like <see cref="Authorize"/>, and reads the same three cookies,
    /// all <c>Path=/</c>. An unknown, expired or malformed handle, or a client id
    /// that is not the stored one, redirects to the accounts page that says the
    /// request expired. Not counted on the network (owner, OI-326 row 473): a resume
    /// writes no new pending request, and the gateway leaves it, as <see cref="Authorize"/>,
    /// to its general bucket. A code it issues counts on its person's budget, and the
    /// pending request it finishes then counts on that person (OI-326 PR E, R1).
    /// <c>deny_consent=true</c> is the consent page's No (OI-293 P5): the request ends
    /// with <c>access_denied</c> at the consent step; any other value is ignored.
    /// </remarks>
    [HttpGet("authorize/resume")]
    [AllowAnonymous]
    // The sign-in pages send people back here to finish what a linked application asked for.
    [NavigableFromOtherSites]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status302Found)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ResumeAuthorize(
        [FromQuery(Name = "client_id")] string? clientId,
        [FromQuery(Name = "auth_request")] string? authRequest,
        [FromQuery(Name = "skip_organization")] string? skipOrganization,
        [FromQuery(Name = "deny_consent")] string? denyConsent,
        CancellationToken cancellationToken)
    {
        var command = new ResumeAuthorizationCommand(
            clientId,
            authRequest,
            // Exactly "true", as create_organization: any other value is ignored.
            SkipOrganization: string.Equals(skipOrganization, "true", StringComparison.Ordinal),
            IdpSessionCookie.Read(Request, _idpSettings),
            StepUpCookie.Read(Request, _idpSettings),
            GetClientIpAddress(),
            GetUserAgent(),
            AppMfaCookie.Read(Request),
            // Exactly "true", as skip_organization.
            DenyConsent: string.Equals(denyConsent, "true", StringComparison.Ordinal));

        var result = await _sender.Send(command, cancellationToken);

        return result.Match(AuthorizeRedirect, errors => Problem(errors));
    }

    /// <summary>
    /// The 302 an authorize decision ends in, with the step-up cookie and the
    /// application two-step cookie (S23) written or expired as the handler decided.
    /// Cookie writes belong to this layer; the handler only decides.
    /// </summary>
    private IActionResult AuthorizeRedirect(AuthorizeResult response)
    {
        if (response.StepUpTicketToSet is { } ticket)
        {
            StepUpCookie.Apply(Response, ticket, _idpSettings);
        }
        else if (response.ClearStepUpTicket)
        {
            StepUpCookie.Delete(Response, _idpSettings);
        }

        if (response.AppMfaTicketToSet is { } appMfaTicket)
        {
            AppMfaCookie.Apply(Response, appMfaTicket);
        }
        else if (response.ClearAppMfaTicket)
        {
            AppMfaCookie.Delete(Response);
        }

        return Redirect(response.RedirectUrl);
    }

    /// <summary>
    /// OAuth 2.0 token endpoint (RFC 6749 §3.2, form-encoded). Supports the
    /// authorization_code grant (PKCE mandatory; a public client sends no client
    /// authentication, a server-side application authenticates with its sign-in
    /// key, private_key_jwt, OI-171), the refresh_token grant (the same), and the
    /// client_credentials grant for a machine client authenticated with
    /// private_key_jwt and its machine key (OI-128), and the token-exchange grant
    /// (RFC 8693) for a server acting for its own signed-in users with its delegation
    /// key, in the applications opened to it (OI-293). Every answer that carries a
    /// token is sent with <c>Cache-Control: no-store</c> (RFC 6749 §5.1). A request whose client
    /// assertion verifies counts on its application's budget, any other on its address's (OI-178).
    /// </summary>
    [HttpPost("token")]
    [StopsWithItsCaller("Its product is the answer: a token that does not reach a caller who left")]
    [AllowAnonymous]
    [EnableRateLimiting("token")]
    [ClassifiesTokenClient]
    [Consumes("application/x-www-form-urlencoded")]
    [ProducesResponseType(typeof(OAuthTokenResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Token([FromForm] OAuthTokenRequest request, CancellationToken cancellationToken)
    {
        switch (request.GrantType)
        {
            case "authorization_code":
            {
                var command = new ExchangeAuthorizationCodeCommand(
                    request.Code,
                    request.RedirectUri,
                    request.ClientId,
                    request.CodeVerifier,
                    GetClientIpAddress(),
                    GetUserAgent(),
                    GetDeviceId(),
                    request.ClientAssertionType,
                    request.ClientAssertion,
                    FormResource(request),
                    ResourceRepeated: IsResourceRepeated());

                var result = await _sender.Send(command, cancellationToken);

                return result.Match<IActionResult>(
                    response => NoStore(Ok(response)),
                    errors => Problem(errors));
            }

            case "refresh_token":
            {
                // client_id is optional on this grant. When sent, it must name the
                // application the token was issued to, and it is what earns that
                // application's token the replay grace (RFC 6749 §6). A server-side
                // application's bound token needs its client assertion (OI-171). No
                // rate-limit identity is asked for: no cookie is written here (OI-326 PR D).
                var command = new RefreshTokenCommand(
                    request.RefreshToken ?? string.Empty,
                    GetClientIpAddress(),
                    GetUserAgent(),
                    ClientId: request.ClientId,
                    ClientAssertionType: request.ClientAssertionType,
                    ClientAssertion: request.ClientAssertion,
                    Resource: FormResource(request),
                    ResourceRepeated: IsResourceRepeated());

                var result = await _sender.Send(command, cancellationToken);

                return result.Match<IActionResult>(
                    response => NoStore(Ok(new OAuthTokenResponse
                    {
                        AccessToken = response.AccessToken,
                        ExpiresIn = response.ExpiresIn,
                        RefreshToken = response.RefreshToken,
                        RefreshExpiresIn = response.RefreshExpiresIn,
                        Scope = response.Scope
                    })),
                    errors => Problem(errors));
            }

            case "client_credentials":
            {
                // A machine client (OI-128): an application's own server, authenticated by an
                // assertion signed with its machine key (private_key_jwt). No browser is involved,
                // so no cookie is read or written and no Origin applies; the signed assertion and
                // its single-use jti are the binding, under this action's "token" rate limit.
                var command = new ClientCredentialsCommand(
                    request.ClientAssertionType,
                    request.ClientAssertion,
                    request.ClientId,
                    request.Scope,
                    GetClientIpAddress());

                var result = await _sender.Send(command, cancellationToken);

                return result.Match<IActionResult>(
                    response => NoStore(Ok(response)),
                    errors => Problem(errors));
            }

            case TokenExchangeGrant.GrantType:
            {
                // OAuth token exchange (RFC 8693, OI-293): a server holding a delegation key acts
                // for a person signed in to its own application, in an application opened to it.
                // Authenticated like the machine grant, by its signed assertion and single-use
                // jti; no browser, no cookie, no Origin.
                var command = new TokenExchangeCommand(
                    request.ClientAssertionType,
                    request.ClientAssertion,
                    request.ClientId,
                    request.SubjectToken,
                    request.SubjectTokenType,
                    request.RequestedTokenType,
                    request.ActorToken,
                    request.ActorTokenType,
                    request.Audience,
                    AudienceRepeated: IsFormFieldRepeated(AudienceParameter),
                    Resource: FormResource(request),
                    request.Scope,
                    GetClientIpAddress());

                var result = await _sender.Send(command, cancellationToken);

                return result.Match<IActionResult>(
                    response => NoStore(Ok(response)),
                    errors => Problem(errors));
            }

            default:
                return Problem([Auth.Domain.Errors.AuthErrors.UnsupportedGrantType]);
        }
    }

    /// <summary>
    /// RFC 6749 §5.1: a response carrying a token is never cached, by a proxy or by the
    /// client. <c>Pragma: no-cache</c> for HTTP/1.0 caches, as the RFC's own example sends it.
    /// </summary>
    private IActionResult NoStore(IActionResult result)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers.Pragma = "no-cache";
        return result;
    }

    /// <summary>
    /// Whether the token request's form carried <c>resource</c> more than once: model binding
    /// keeps the first value only, and a repeated parameter must not pass as one (OI-293 P1).
    /// </summary>
    private bool IsResourceRepeated() => IsFormFieldRepeated(ResourceParameter);

    /// <summary>
    /// Whether the token request's form carried <paramref name="name"/> more than once: model
    /// binding keeps the first value only, and a repeated parameter must not pass as one.
    /// </summary>
    private bool IsFormFieldRepeated(string name) =>
        Request.HasFormContentType && Request.Form[name].Count > 1;

    /// <summary>
    /// The token request's <c>resource</c>: model binding turns <c>resource=</c> into null, which
    /// would read as "not sent"; present but empty is a value, and never an application's address
    /// (RFC 8707 §2: an absolute URI). Null only when the form did not carry the parameter.
    /// </summary>
    private string? FormResource(OAuthTokenRequest request) =>
        request.Resource ??
        (Request.HasFormContentType && Request.Form.ContainsKey(ResourceParameter) ? string.Empty : null);

    /// <summary>
    /// OIDC RP-Initiated Logout: where a relying party sends the browser to end
    /// the single sign-on session it cannot reach itself.
    /// </summary>
    /// <remarks>
    /// A GET, because the specification defines this as a navigation rather than
    /// an API call — the browser arrives carrying the SSO cookie and no bearer
    /// token. It does not sign anyone out on its own: with no id_token_hint to
    /// prove who is asking (this provider issues no id tokens), acting here would
    /// let any page sign our users out by loading this URL in an image tag. It
    /// decides where to send the browser, and the user answers on the next screen.
    /// <para>
    /// <c>post_logout_redirect_uri</c> brings the browser back to the relying
    /// party once no session is left, when it is registered exactly for the
    /// application in <c>client_id</c>. The second form, <c>plr</c>, is internal:
    /// the accounts logout page names the same registered address by its hash,
    /// because its own URLs never carry a whole address.
    /// </para>
    /// <para>
    /// <c>ui_locales</c> (RP-Initiated Logout §2) and <c>ui_theme</c> shape the
    /// accounts logout pages as they shape the sign-in pages.
    /// </para>
    /// </remarks>
    [HttpGet("end-session")]
    [AllowAnonymous]
    // Linked applications on other sites send people here to sign out (OI-326 B3, row 475 (d)).
    [NavigableFromOtherSites]
    // Reads the sign-on cookie to send the browser on to the sign-out screen, where the person
    // answers (it signs no one out itself, and ends only a session it finds idle): nothing
    // guessed, and an office signing out at once must not meet a page's number. On the token
    // endpoint's policy (OI-326 B2), on the person its rate-limit identity names (OI-326 PR D).
    [EnableRateLimiting("token")]
    [ReadsRateLimitIdentity]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status302Found)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> EndSession(
        [FromQuery(Name = "client_id")] string? clientId,
        [FromQuery(Name = "state")] string? state,
        [FromQuery(Name = "post_logout_redirect_uri")] string? postLogoutRedirectUri,
        [FromQuery(Name = PostLogoutReturnHash.Parameter)] string? postLogoutReturnHash,
        [FromQuery(Name = PresentationHintsQuery.UiLocales)] string? uiLocales,
        [FromQuery(Name = PresentationHintsQuery.UiTheme)] string? uiTheme,
        CancellationToken cancellationToken)
    {
        var command = new EndSessionCommand(
            clientId,
            state,
            IdpSessionCookie.Read(Request, _idpSettings),
            postLogoutRedirectUri,
            postLogoutReturnHash,
            uiLocales,
            uiTheme);

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            response => Redirect(response.RedirectUrl),
            errors => Problem(errors));
    }

    /// <summary>
    /// Ends the single sign-on session after the user confirmed it on the
    /// logout screen.
    /// </summary>
    /// <remarks>
    /// Anonymous by necessity, not by oversight: the browser was steered here by
    /// another site and carries no bearer token. The SSO cookie is the credential,
    /// and its SameSite=Lax setting is what stops a cross-site page from forging
    /// this call — Lax withholds the cookie from cross-site POSTs, so a forged
    /// request arrives with nothing to act on.
    /// </remarks>
    [HttpPost("end-session")]
    [AllowAnonymous]
    // It ends a session by the sign-on cookie and creates nothing, as GET end-session does, so it is on
    // the token endpoint's policy (OI-326 PR D), never on the sign-in failure allowance: a sign-out is not a
    // failed sign-in. On the person its rate-limit identity names, else on the network.
    [EnableRateLimiting("token")]
    [ReadsRateLimitIdentity]
    [RequireFirstPartyOrigin]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ConfirmEndSession(CancellationToken cancellationToken)
    {
        var command = new ConfirmEndSessionCommand(IdpSessionCookie.Read(Request, _idpSettings));
        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ =>
            {
                IdpSessionCookie.Delete(Response, _idpSettings);
                return NoContent();
            },
            errors => Problem(errors));
    }

    /// <summary>
    /// A server-side application signs a person out from its server: their session at the
    /// application, and the single sign-on session of the browser they signed in from (OI-183).
    /// Advertised in the discovery document as <c>server_end_session_endpoint</c>.
    /// </summary>
    /// <remarks>
    /// No confirmation, unlike GET end-session, because the request proves who asks: an assertion
    /// signed by the application's sign-in key (<c>private_key_jwt</c>) and the session's refresh
    /// token, bound to that key. No cookie is read and no Origin is needed, so no page in a browser
    /// can make this call do anything. Answers whether this call ended the linked sign-in, never
    /// whether the browser holds none: the application then always sends the browser to the
    /// end-session endpoint, which reads its cookie and, when this call ended the browser's
    /// session, finds nothing to ask and sends it straight back. On the token budget beside
    /// revocation, its sibling: one call per sign-out, and nothing here can be guessed.
    /// </remarks>
    [HttpPost("end-session/server")]
    [AllowAnonymous]
    [EnableRateLimiting("token")]
    [Consumes("application/x-www-form-urlencoded")]
    [ProducesResponseType(typeof(ServerSignOutResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> EndSessionFromServer([FromForm] ServerSignOutRequest request, CancellationToken cancellationToken)
    {
        var command = new ServerSignOutCommand(
            request.RefreshToken ?? string.Empty,
            request.ClientId,
            request.ClientAssertionType,
            request.ClientAssertion,
            GetClientIpAddress());

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            response => NoStore(Ok(response)),
            errors => Problem(errors));
    }

    /// <summary>
    /// What the organization-creation page may offer the signed-in user for an
    /// application: <c>canCreate</c>, the per-user <c>limit</c>, and the
    /// <c>ownedOrganizations</c> that could be set up instead.
    /// </summary>
    /// <remarks>
    /// Authenticated by the single sign-on cookie, as the sign-out confirmation
    /// is, so it answers for the user the authorize endpoint sees; a bearer token
    /// alone authenticates nothing here. No usable session is 401. So is, when
    /// <c>authRequest</c> is a well-formed handle (OI-150), a handle that names no
    /// live request of this application, and, for a stored request that demanded
    /// a fresh sign-in, a sign-in made before it or older than the finish window.
    /// So is, with or without a handle, a session that does not meet the
    /// application's demands (OI-301): its two-step requirement under
    /// <c>Enforce</c>, or its re-authentication window. Those are checked before
    /// the email or the organizations are read.
    /// </remarks>
    [HttpGet("organization-setup")]
    [AllowAnonymous]
    [EnableRateLimiting("sign-in-page")]
    [RequireFirstPartyOrigin]
    [ProducesResponseType(typeof(OrganizationSetupState), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetOrganizationSetup(
        [FromQuery(Name = "clientId")] string? clientId,
        [FromQuery(Name = "authRequest")] string? authRequest,
        CancellationToken cancellationToken)
    {
        var query = new GetOrganizationSetupQuery(
            IdpSessionCookie.Read(Request, _idpSettings), clientId, authRequest);
        var result = await _sender.Send(query, cancellationToken);

        return result.Match<IActionResult>(
            response => response.SignInRequired ? Unauthorized() : Ok(response.State),
            errors => Problem(errors));
    }

    /// <summary>
    /// The account bar of a linked application: who is signed in to IAM in this browser, and
    /// the tiles of the applications they can open.
    /// </summary>
    /// <remarks>
    /// Authenticated by the single sign-on cookie alone, as the organization-setup state is; a
    /// bearer token authenticates nothing here. No usable session is 401, which the bar shows
    /// as Sign in. Read only by the accounts app's bar pages, framed inside an application on the
    /// IAM site itself or on a subdomain of it, so only the accounts app's Origin is answered: a
    /// page on the site or on a sibling subdomain is same-site and SameSite would hand it the
    /// cookie. Throttled at the edge on the 'api' policy (its own gateway route): every page
    /// view of a linked application reads it, which is page traffic, not sign-in traffic.
    /// <para>
    /// One of the two places that give back the rate-limit identity (OI-326 PR D), with the refresh
    /// that confirms its session: with a live session, a browser whose identity is missing or does not
    /// verify (expired among them), or whose own has less than half a lifetime left, gets the person's from
    /// the record the query asks (rows 484 (a) and 485 (a)), signed at most once per person per eighth of a
    /// lifetime. One whose identity names another person has it expired, and nothing signed in its place
    /// (review of #231). A person signed in before the identity existed has it from their first bar or renewal.
    /// </para>
    /// </remarks>
    [HttpGet("account-bar")]
    [AllowAnonymous]
    [RequireAccountsOrigin]
    [ReadsRateLimitIdentity]
    [ProducesResponseType(typeof(AccountBarDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetAccountBar([FromServices] TimeProvider clock, CancellationToken cancellationToken)
    {
        // The person this request's rate-limit identity names, and when it ends, as RateLimitIdentityMiddleware verified it.
        var identity = RateLimitIdentityHolder.IdentityOf(HttpContext);
        var query = new GetAccountBarQuery(
            IdpSessionCookie.Read(Request, _idpSettings),
            identity?.Person,
            identity?.EndsAt);
        var result = await _sender.Send(query, cancellationToken);

        return result.Match<IActionResult>(
            response =>
            {
                if (response.SignInRequired)
                {
                    return NoStore(Unauthorized());
                }

                if (response.RateLimitIdentity is { } identity)
                {
                    RateLimitIdentityCookie.Apply(Response, identity, clock);
                }
                else if (response.ExpiresRateLimitIdentity)
                {
                    RateLimitIdentityCookie.Delete(Response, _idpSettings);
                }

                return NoStore(Ok(response.Account));
            },
            errors => Problem(errors));
    }

    /// <summary>
    /// What the consent page shows (OI-293 P5): the program asking, by the origin of its
    /// registered redirect URI, the application it signs in to, the account, and the applications
    /// it would act in for that person.
    /// </summary>
    /// <remarks>
    /// Authenticated by the single sign-on cookie alone, as the organization-creation state is.
    /// Bound to the running sign-in request: <c>authRequest</c> must be the handle of a live stored
    /// request of <c>clientId</c>; with none, a malformed one, another client's, or, for a stored
    /// request that demanded a fresh sign-in, a sign-in made before it or older than the finish
    /// window, the answer is 401. So is a request whose application no longer admits the person
    /// or no longer acts for its users.
    /// </remarks>
    [HttpGet("delegation-consent")]
    [AllowAnonymous]
    [EnableRateLimiting("sign-in-page")]
    [RequireFirstPartyOrigin]
    [ProducesResponseType(typeof(DelegationConsentState), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetDelegationConsent(
        [FromQuery(Name = "clientId")] string? clientId,
        [FromQuery(Name = "authRequest")] string? authRequest,
        CancellationToken cancellationToken)
    {
        var query = new GetDelegationConsentQuery(
            IdpSessionCookie.Read(Request, _idpSettings), clientId, authRequest);
        var result = await _sender.Send(query, cancellationToken);

        return result.Match<IActionResult>(
            response => response.SignInRequired ? Unauthorized() : NoStore(Ok(response.State)),
            errors => Problem(errors));
    }

    /// <summary>
    /// The consent page's Agree (OI-293 P5): keeps the signed-in person's agreement that the
    /// application of the running sign-in request may act for them, for the program address of
    /// that request. 204 whether it was kept now or already was; the page then resumes the request.
    /// </summary>
    /// <remarks>
    /// The body names only the request (<c>clientId</c>, <c>authRequest</c>): the person comes from
    /// the single sign-on cookie, the application and the program address from the stored request,
    /// never from anything the page sends. The cookie is the credential, so the first-party Origin
    /// barrier guards it against a page on a sibling site, and SameSite against a cross-site one,
    /// as for the organization step. Every refusal of the state above is 401 here too, and nothing
    /// is written.
    /// </remarks>
    [HttpPost("delegation-consent")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [RequireFirstPartyOrigin]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GrantDelegationConsent(
        [FromBody] GrantDelegationConsentRequest request,
        CancellationToken cancellationToken)
    {
        var command = new GrantDelegationConsentCommand(
            IdpSessionCookie.Read(Request, _idpSettings),
            request.ClientId,
            request.AuthRequest,
            GetClientIpAddress());

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            response => response.SignInRequired ? Unauthorized() : NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// The organization-creation step: creates the signed-in user's organization
    /// (or sets up one they own), enables the application for it and grants the
    /// application's creator role there, in one transaction. Repeating it for an
    /// organization already set up changes nothing.
    /// </summary>
    /// <remarks>
    /// The cookie is the credential, so the first-party Origin barrier guards it
    /// against a page on a sibling site, and its SameSite=Lax setting against a
    /// cross-site one, as for the sign-out confirmation. It obeys the same
    /// <c>authRequest</c> rules and the same application demands as the state
    /// above (OI-150, OI-301): where they refuse, 401 and nothing is written.
    /// </remarks>
    [HttpPost("organization-setup")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [RequireFirstPartyOrigin]
    [ProducesResponseType(typeof(SetUpOrganizationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetUpOrganization(
        [FromBody] SetUpOrganizationRequest request,
        CancellationToken cancellationToken)
    {
        var command = new SetUpOrganizationCommand(
            IdpSessionCookie.Read(Request, _idpSettings),
            request.ClientId,
            request.Name,
            request.OrganizationId,
            request.AuthRequest);

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            response => response.SignInRequired
                ? Unauthorized()
                : Ok(new SetUpOrganizationResponse(response.OrganizationId!.Value)),
            errors => Problem(errors));
    }

    /// <summary>
    /// Logs out the current user and revokes their tokens.
    /// </summary>
    /// <param name="request">Logout options</param>
    /// <returns>Success status</returns>
    [HttpPost("logout")]
    [Authorize]
    [ClearsFirstPartySession]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Logout([FromBody] LogoutRequest? request, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var command = new LogoutCommand(
            userId,
            request?.RefreshToken,
            GetAccessToken(),
            GetClientIpAddress(),
            request?.LogoutAllDevices ?? false,
            GetCurrentSessionId(),
            IdpSessionCookie.Read(Request, _idpSettings));

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ =>
            {
                IdpSessionCookie.Delete(Response, _idpSettings);
                return NoContent();
            },
            errors => Problem(errors));
    }

    /// <summary>
    /// Signs this browser out with the first-party refresh cookie alone, no bearer.
    /// </summary>
    /// <remarks>
    /// The bearer sign-out above answers 401 before anything runs when the access
    /// token has expired or was refused - an idle tab whose last refresh failed -
    /// and the HttpOnly cookie would then outlive a sign-out the screen reports
    /// as done. This ends the cookie's session through the same revocation, and
    /// deletes the cookie. Only the app the Origin names can use it (its cookie is
    /// the only one read), and SameSite=Strict keeps it off every cross-site
    /// request. When <c>sessionId</c> is given and the cookie now belongs to another
    /// session, nothing is ended: a new sign-in happened since. Without a refresh cookie, the
    /// SSO session the browser's cookie names ends only when it belongs to the person whose
    /// <c>sessionId</c> this is (OI-155). Rate-limited on the <c>token</c> policy at both hosts
    /// (OI-326 B2 and PR C), on the person its rate-limit identity names (PR D).
    /// </remarks>
    [HttpPost("logout/cookie")]
    [AllowAnonymous]
    [EnableRateLimiting("token")]
    // On the person its rate-limit identity names (OI-326 PR D).
    [ReadsRateLimitIdentity]
    [RequireFirstPartyOrigin]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(LogoutWithRefreshCookieResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> LogoutWithRefreshCookie(
        [FromBody] LogoutWithRefreshCookieRequest? request,
        [FromServices] IFirstPartyOriginResolver originResolver,
        CancellationToken cancellationToken)
    {
        if (originResolver.Resolve(Request) is not { } app)
        {
            return Problem([Auth.Domain.Errors.AuthErrors.FirstPartyOriginRequired]);
        }

        if (FirstPartyRefreshCookie.Read(Request, app) is not { } refreshToken)
        {
            // No refresh cookie: once the browser's SSO session went idle, the app's own refresh
            // was refused, and that refusal deleted it (OI-155). The SSO session the browser's
            // cookie names still ends, for the person whose session the app names, and only then
            // does its cookie go.
            if (request?.SessionId is { } sessionId &&
                IdpSessionCookie.Read(Request, _idpSettings) is { } idpSessionToken)
            {
                var signedOut = await _sender.Send(
                    new LogoutWithIdpSessionCookieCommand(sessionId, idpSessionToken), cancellationToken);
                if (signedOut is { IsError: false, Value.IdpSessionEnded: true })
                {
                    IdpSessionCookie.Delete(Response, _idpSettings);
                }
            }

            return Ok(new LogoutWithRefreshCookieResult(Ended: true));
        }

        var result = await _sender.Send(
            new LogoutWithRefreshCookieCommand(
                refreshToken, request?.SessionId, IdpSessionCookie.Read(Request, _idpSettings)),
            cancellationToken);

        return result.Match<IActionResult>(
            outcome =>
            {
                if (outcome.Ended)
                {
                    FirstPartyRefreshCookie.Delete(Response, app);
                    IdpSessionCookie.Delete(Response, _idpSettings);
                }

                return Ok(outcome);
            },
            errors => Problem(errors));
    }

    /// <summary>
    /// Changes the current user's password.
    /// </summary>
    /// <remarks>
    /// The current password is checked as at a sign-in: a wrong one is 400
    /// <c>User.InvalidCurrentPassword</c>, counted in the same count and with the same numbers. 403
    /// <c>User.AccountLockedUntil</c>, <c>User.AccountLocked</c> or
    /// <c>User.AccountLockedResetRequired</c> while a lock, or the limit of the client's address,
    /// refuses it; 403 <c>User.AccountInactive</c> or <c>User.AccountPending</c> for an account that
    /// may not sign in.
    /// </remarks>
    /// <param name="request">Password change request with current and new passwords.</param>
    /// <returns>Success status</returns>
    [HttpPost("change-password")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var command = new ChangePasswordCommand(
            userId,
            request.CurrentPassword,
            request.NewPassword,
            request.TerminateSessions,
            GetCurrentSessionId(),
            IdpSessionCookie.Read(Request, _idpSettings),
            request.ConfirmNewPassword,
            GetClientIpAddress(),
            GetUserAgent(),
            GetDeviceId());

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Chooses the new password a sign-in was held for, and completes that sign-in (OI-318). An
    /// account whose password an administrator chose answers a correct sign-in with
    /// <c>requiresPasswordChange</c> and a <c>passwordChangeTicket</c>, and no session.
    /// </summary>
    /// <remarks>
    /// 400 <c>Auth.SessionExpired</c> when the ticket has ended, was used, or its account's password was
    /// replaced meanwhile: the person signs in again. A password the policy refuses is a 400 with the same
    /// codes as a change of password, and the ticket still works.
    /// </remarks>
    /// <param name="request">The ticket and the new password.</param>
    /// <returns>The same session a sign-in issues.</returns>
    [HttpPost("change-password/sign-in")]
    [AllowAnonymous]
    // One sign-in, one permit, like the password sign-in.
    [EnableRateLimiting("login")]
    [RequireFirstPartyOrigin]
    [IssuesFirstPartySession]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> SignInWithNewPassword(
        [FromBody] SignInWithNewPasswordRequest request, CancellationToken cancellationToken)
    {
        var command = new SignInWithNewPasswordCommand(
            request.Ticket,
            request.NewPassword,
            request.ConfirmNewPassword,
            GetDeviceId(),
            GetClientIpAddress(),
            GetUserAgent());

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            response => Ok(response),
            errors => Problem(errors));
    }

    /// <summary>
    /// Removes the current user's password (OI-215): from then on the account signs in
    /// with a code emailed to its address. Needs email sending on, a confirmed address,
    /// no emailed second factor, and a recent sign-in that proved the password (and the
    /// authenticator app when it is bound). Other devices are signed out; this one stays.
    /// </summary>
    [HttpPost("remove-password")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    // Auth.ReauthenticationRequired | User.EmailNotConfirmed
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    // User.PasswordNotSet | PasswordRemovalRequiresEmail | PasswordRemovalBlockedByEmailCodeFactor
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RemovePassword(CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var result = await _sender.Send(
            new RemovePasswordCommand(userId, GetCurrentSessionId(), IdpSessionCookie.Read(Request, _idpSettings)),
            cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Initiates a password reset flow by generating a reset token.
    /// </summary>
    /// <param name="request">Email address for password reset.</param>
    /// <returns>Reset token information (in production, sent via email).</returns>
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [PassedBotCheckExtendsAllowance]
    [ProducesResponseType(typeof(ForgotPasswordResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest request, CancellationToken cancellationToken)
    {
        var command = new ForgotPasswordCommand(request.Email, GetClientIpAddress(), request.BotToken);
        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            response => Ok(response),
            errors => Problem(errors));
    }

    /// <summary>
    /// Resets a user's password using a reset token.
    /// </summary>
    /// <param name="request">Reset token and new password.</param>
    /// <returns>Success status</returns>
    [HttpPost("reset-password")]
    [AllowAnonymous]
    [EnableRateLimiting("password-reset")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        var command = new ResetPasswordCommand(
            request.Token,
            request.NewPassword,
            request.TerminateSessions,
            request.ConfirmNewPassword);

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Gets the current user's active sessions.
    /// </summary>
    /// <returns>List of active sessions</returns>
    [HttpGet("sessions")]
    [Authorize]
    [ProducesResponseType(typeof(IReadOnlyList<SessionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetSessions(
        [FromQuery] string? sortBy = null,
        [FromQuery] SortDirection sortDirection = SortDirection.Asc,
        CancellationToken cancellationToken = default)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var query = new GetUserSessionsQuery(userId, GetCurrentSessionId(), sortBy, sortDirection);
        var result = await _sender.Send(query, cancellationToken);

        return result.Match<IActionResult>(
            sessions => Ok(sessions),
            errors => Problem(errors));
    }

    /// <summary>
    /// Terminates a specific session.
    /// </summary>
    /// <param name="sessionId">The ID of the session to terminate.</param>
    /// <returns>Success status</returns>
    [HttpDelete("sessions/{sessionId:guid}")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> TerminateSession(Guid sessionId, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var command = new TerminateSessionCommand(userId, sessionId);
        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => NoContent(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Terminates all sessions except the current one.
    /// </summary>
    /// <returns>Number of sessions terminated</returns>
    [HttpDelete("sessions")]
    [Authorize]
    [ProducesResponseType(typeof(TerminatedCountResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> TerminateAllSessions(CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        // Exclude the current session and, if this browser holds one, its SSO
        // session — signing out everywhere should not sign out here.
        var command = new TerminateAllSessionsCommand(
            userId,
            GetCurrentSessionId(),
            IdpSessionCookie.Read(Request, _idpSettings));
        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            count => Ok(new TerminatedCountResponse(count)),
            errors => Problem(errors));
    }

    /// <summary>
    /// Gets the browsers the current user has signed in from.
    /// </summary>
    /// <returns>List of known devices</returns>
    [HttpGet("devices")]
    [Authorize]
    [ProducesResponseType(typeof(IReadOnlyList<KnownDeviceDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetKnownDevices(CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var query = new GetKnownDevicesQuery(userId, GetCurrentSessionId());
        var result = await _sender.Send(query, cancellationToken);

        return result.Match<IActionResult>(
            devices => Ok(devices),
            errors => Problem(errors));
    }

    /// <summary>
    /// Forgets a browser: removes its recognition record and ends every session
    /// it still holds and its single sign-on, so it asks for a sign-in in every
    /// application. The browser carrying the current session cannot be
    /// forgotten — signing out is what ends that one.
    /// </summary>
    /// <param name="deviceId">The ID of the device to forget.</param>
    /// <returns>Number of sessions ended</returns>
    [HttpDelete("devices/{deviceId:guid}")]
    [Authorize]
    [ProducesResponseType(typeof(TerminatedCountResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ForgetKnownDevice(Guid deviceId, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var command = new ForgetKnownDeviceCommand(userId, deviceId, GetCurrentSessionId());
        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            count => Ok(new TerminatedCountResponse(count)),
            errors => Problem(errors));
    }

    /// <summary>
    /// Gets the current user's recent sign-in attempts, successful and failed.
    /// Read-only: this is the record of what happened, not a set of live
    /// credentials, so nothing here can be revoked.
    /// </summary>
    /// <param name="take">How many entries to return (1-100).</param>
    /// <returns>List of recent login attempts</returns>
    [HttpGet("login-history")]
    [Authorize]
    [ProducesResponseType(typeof(IReadOnlyList<LoginAttemptDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetLoginHistory(
        [FromQuery] int take = 20,
        CancellationToken cancellationToken = default)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var query = new GetLoginHistoryQuery(userId, take);
        var result = await _sender.Send(query, cancellationToken);

        return result.Match<IActionResult>(
            attempts => Ok(attempts),
            errors => Problem(errors));
    }

    /// <summary>
    /// Gets the current authenticated user's information.
    /// </summary>
    /// <returns>User information</returns>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType(typeof(UserInfo), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public IActionResult GetCurrentUser()
    {
        var userInfo = new UserInfo
        {
            Id = GetCurrentUserId(),
            Email = User.FindFirstValue(JwtClaimNames.Email) ?? string.Empty,
            FirstName = User.FindFirstValue(JwtClaimNames.GivenName) ?? string.Empty,
            LastName = User.FindFirstValue(JwtClaimNames.FamilyName) ?? string.Empty,
            DisplayName = User.FindFirstValue(JwtClaimNames.Name),
            PreferredLanguage = User.FindFirstValue(JwtClaimNames.Locale),
            TimeZone = User.FindFirstValue(JwtClaimNames.TimeZone),
            Theme = User.FindFirstValue(JwtClaimNames.Theme),
            Roles = User.FindAll(JwtClaimNames.Roles).Select(c => c.Value).ToList(),
            Permissions = User.FindAll(JwtClaimNames.Permissions).Select(c => c.Value).ToList(),
            // The token's mfa_req, echoed: present only while platform authority is
            // withheld, so its absence is "none".
            MfaRequirement = User.FindFirstValue(JwtClaimNames.MfaRequirement) ?? MfaRequirementValues.None
        };

        return Ok(userInfo);
    }

    /// <summary>
    /// The OpenID Connect UserInfo endpoint (OIDC Core §5.3), for applications.
    /// </summary>
    /// <remarks>
    /// Accepts an application's access token, and only here: the scheme it names takes exactly
    /// one application audience, which every other action refuses. The answer is the user's
    /// profile as it is now, limited to the scopes the token was granted. The token is read from
    /// the Authorization header only; a form field or query parameter named access_token is
    /// ignored. A subject that can no longer be served (deleted, deactivated, locked) is refused
    /// exactly as a revoked token is, so the caller learns nothing about why.
    /// </remarks>
    /// <returns>The standard claims the token's scopes allow.</returns>
    [HttpGet("userinfo")]
    [HttpPost("userinfo")]
    [Authorize(AuthenticationSchemes = AccessTokenValidation.UserInfoScheme)]
    [SameAnswerAsBlacklist]
    [ProducesResponseType(typeof(OidcUserInfoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetOidcUserInfo(CancellationToken cancellationToken)
    {
        var result = await _sender.Send(GetOidcUserInfoQuery.FromPrincipal(User), cancellationToken);

        if (result.IsError)
        {
            BearerTokenRejection.Reject(HttpContext, ChallengeReasonCodes.TokenRevoked);
            return new EmptyResult();
        }

        Response.Headers.CacheControl = "no-store";
        return Ok(result.Value);
    }

    /// <summary>
    /// Revokes an access or refresh token (RFC 7009).
    /// </summary>
    /// <remarks>
    /// Whoever holds a token may revoke it, a server-side application's bound refresh token
    /// included: a client assertion sent here is ignored (OI-171). RFC 7009 §2.1 lets a server
    /// authenticate confidential clients at this endpoint; this one accepts the holder's
    /// revocation instead, deliberately, since revoking only takes access away.
    /// </remarks>
    /// <param name="request">The token to revoke.</param>
    /// <returns>Success status</returns>
    [HttpPost("revoke")]
    [AllowAnonymous]
    [EnableRateLimiting("token")]
    // The media type RFC 7009 mandates, and the one the discovery document
    // promises by listing this address as revocation_endpoint.
    [Consumes("application/x-www-form-urlencoded")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> RevokeToken([FromForm] RevokeTokenRequest request, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();

        var command = new RevokeTokenCommand(
            request.Token,
            request.ParsedTokenTypeHint,
            userId);

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            _ => Ok(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Sends the signed-in person a link, to their own address, to set a password (S13): the
    /// set-password panel of the profile and of the forced password change. The address is the
    /// session's account's, never one the request names.
    /// </summary>
    /// <remarks>
    /// Signed in, so no bot check: the anonymous forgot-password request carries one, and the
    /// panel used to call it. One live link per account, as there. An issued link is audited
    /// (<c>password.reset_link_issued</c>). Rate-limited by the <c>login</c> policy.
    /// </remarks>
    /// <returns>Where the link went, masked, and until when it works.</returns>
    [HttpPost("me/password-setup-link")]
    [Authorize]
    [EnableRateLimiting("login")]
    [ProducesResponseType(typeof(PasswordResetLinkResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> RequestPasswordSetupLink(CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var result = await _sender.Send(new RequestPasswordSetupLinkCommand(userId), cancellationToken);

        return result.Match<IActionResult>(
            response => Ok(response),
            errors => Problem(errors));
    }

    /// <summary>
    /// Sends a verification OTP to the authenticated user's email.
    /// </summary>
    /// <returns>OTP expiration time and masked email</returns>
    [HttpPost("send-verification-email")]
    [Authorize]
    [EnableRateLimiting("login")]
    [ProducesResponseType(typeof(SendEmailVerificationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> SendVerificationEmail(CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        if (userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var command = new SendEmailVerificationCommand(userId);
        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            response => Ok(response),
            errors => Problem(errors));
    }

    /// <summary>
    /// Verifies a user's email address using a 6-digit OTP.
    /// The anonymous (email-keyed) path also signs the user in and returns a
    /// login response; the admin (user-id-keyed) path returns 204 No Content.
    /// </summary>
    /// <param name="request">User ID or email address, and the OTP code</param>
    /// <returns>A login response for the self-service path, or no content for the admin path.</returns>
    [HttpPost("verify-email")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [RequireFirstPartyOrigin]
    [IssuesFirstPartySession]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> VerifyEmail([FromBody] VerifyEmailRequest request, CancellationToken cancellationToken)
    {
        var command = new VerifyEmailCommand(
            request.UserId,
            request.Otp,
            request.Email,
            GetClientIpAddress(),
            GetUserAgent(),
            GetDeviceId(request.DeviceId));
        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            response =>
            {
                if (response.Login is null)
                {
                    return NoContent();
                }

                return Ok(response.Login);
            },
            errors => Problem(errors));
    }

    /// <summary>
    /// Resends a verification OTP to the specified email address.
    /// </summary>
    /// <param name="request">Email address</param>
    /// <returns>OTP expiration time and masked email</returns>
    [HttpPost("resend-verification-email")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [ProducesResponseType(typeof(ResendEmailVerificationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ResendVerificationEmail([FromBody] ResendEmailVerificationRequest request, CancellationToken cancellationToken)
    {
        var command = new ResendEmailVerificationCommand(request.Email);
        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            response => Ok(response),
            errors => Problem(errors));
    }

    /// <summary>
    /// Step 1 of the public no-login deletion flow: request a verification
    /// code for an account's email address. Always acknowledges generically —
    /// whether the account exists is never revealed.
    /// </summary>
    [HttpPost("deletion/request")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> RequestPublicDeletion(
        [FromBody] PublicDeletionRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new PublicRequestDeletionCommand(request.Email), cancellationToken);

        return result.Match<IActionResult>(
            _ => Accepted(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Step 2 of the public no-login deletion flow: confirm email possession
    /// with the verification code and schedule the deletion (30-day grace,
    /// then irreversible destruction). Confirming an already-pending deletion
    /// succeeds idempotently.
    /// </summary>
    [HttpPost("deletion/confirm")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ConfirmPublicDeletion(
        [FromBody] ConfirmPublicDeletionRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(
            new ConfirmPublicDeletionCommand(request.Email, request.OtpCode), cancellationToken);

        return result.Match<IActionResult>(
            _ => Accepted(),
            errors => Problem(errors));
    }

    /// <summary>
    /// Recovers an account pending deletion during its grace window,
    /// authenticated by password (and TOTP when 2FA is enabled). Success
    /// cancels the deletion, restores the account and signs the user in.
    /// </summary>
    [HttpPost("deletion/recover")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [RequireFirstPartyOrigin]
    [IssuesFirstPartySession]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Auth.Application.Interfaces.EmailCodeSent), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> RecoverAccount(
        [FromBody] RecoverAccountRequest request, CancellationToken cancellationToken)
    {
        // An account whose second factor is the emailed code asks for its code first,
        // with the same credentials: nothing is recovered, nothing signs in (S24).
        if (request.SendEmailCode)
        {
            var sent = await _sender.Send(
                new SendDeletionRecoveryEmailCodeCommand(
                    request.Email,
                    request.Password,
                    GetClientIpAddress(),
                    Request.Headers.UserAgent.ToString()),
                cancellationToken);

            return sent.Match<IActionResult>(
                response => Accepted(response),
                errors => Problem(errors));
        }

        var result = await _sender.Send(
            new RecoverAccountCommand(
                request.Email,
                request.Password,
                request.TwoFactorCode,
                GetClientIpAddress(),
                Request.Headers.UserAgent.ToString(),
                GetDeviceId()),
            cancellationToken);

        return result.Match<IActionResult>(
            response => Ok(response),
            errors => Problem(errors));
    }

    /// <summary>
    /// Recovers an account pending deletion during its grace window,
    /// authenticated by an external identity provider's ID token (passwordless
    /// accounts). Success cancels the deletion, restores the account and signs
    /// the user in.
    /// </summary>
    [HttpPost("deletion/recover-external")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [RequireFirstPartyOrigin]
    [IssuesFirstPartySession]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> RecoverAccountExternal(
        [FromBody] RecoverAccountExternalRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(
            new RecoverAccountExternalCommand(
                request.Provider,
                request.IdToken,
                request.Nonce,
                request.TwoFactorCode,
                GetClientIpAddress(),
                GetUserAgent(),
                GetDeviceId(),
                ExternalNonceCookie.Read(Request)),
            cancellationToken);

        return result.Match<IActionResult>(
            response =>
            {
                // Recovered and signed in: the nonce is spent. A two-step answer is an
                // error and keeps the cookie for the resubmission with the code.
                ExternalNonceCookie.Clear(Response);
                return Ok(response);
            },
            errors => Problem(errors));
    }

    private string? GetAccessToken()
    {
        var authHeader = Request.Headers.Authorization.FirstOrDefault();
        if (string.IsNullOrEmpty(authHeader) || !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return authHeader["Bearer ".Length..].Trim();
    }
}
