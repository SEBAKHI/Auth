using ErrorOr;

namespace Auth.Domain.Errors;

/// <summary>
/// Domain errors related to authentication operations.
/// </summary>
public static class AuthErrors
{
    public static Error InvalidToken => Error.Validation(
        code: "Auth.InvalidToken",
        description: "The provided token is invalid.");

    public static Error TokenExpired => Error.Validation(
        code: "Auth.TokenExpired",
        description: "The provided token has expired.");

    public static Error TokenRevoked => Error.Forbidden(
        code: "Auth.TokenRevoked",
        description: "The provided token has been revoked.");

    public static Error RefreshTokenNotFound => Error.NotFound(
        code: "Auth.RefreshTokenNotFound",
        description: "The refresh token was not found.");

    public static Error RefreshTokenExpired => Error.Validation(
        code: "Auth.RefreshTokenExpired",
        description: "The refresh token has expired. Please log in again.");

    public static Error RefreshTokenRevoked => Error.Forbidden(
        code: "Auth.RefreshTokenRevoked",
        description: "The refresh token has been revoked.");

    /// <summary>
    /// A browser request from a page that is not one of the platform's own apps
    /// reached an endpoint only those apps may call (password sign-in, the SSO
    /// logout confirmation).
    /// </summary>
    public static Error FirstPartyOriginRequired => Error.Forbidden(
        code: "Auth.FirstPartyOriginRequired",
        description: "This request must come from one of the platform's own sign-in pages. Open the sign-in page of the app you want to use and try again.");

    public static Error SessionNotFound => Error.NotFound(
        code: "Auth.SessionNotFound",
        description: "The session was not found.");

    public static Error SessionExpired => Error.Validation(
        code: "Auth.SessionExpired",
        description: "Your session has expired. Please log in again.");

    public static Error SessionTerminated => Error.Forbidden(
        code: "Auth.SessionTerminated",
        description: "Your session has been terminated.");

    public static Error InvalidGatewayToken => Error.Forbidden(
        code: "Auth.InvalidGatewayToken",
        description: "Invalid or missing gateway token. Direct API access is not allowed.");

    public static Error Unauthorized => Error.Forbidden(
        code: "Auth.Unauthorized",
        description: "You are not authorized to perform this action.");

    public static Error PermissionDenied(string permission) => Error.Forbidden(
        code: "Auth.PermissionDenied",
        description: $"You do not have the required permission: '{permission}'.",
        metadata: new() { ["args"] = new object[] { permission } });

    public static Error ApplicationNotFound(Guid applicationId) => Error.NotFound(
        code: "Auth.ApplicationNotFound",
        description: $"Application with ID '{applicationId}' was not found.",
        metadata: new() { ["args"] = new object[] { applicationId } });

    public static Error ApplicationInactive => Error.Forbidden(
        code: "Auth.ApplicationInactive",
        description: "This application is currently inactive.");

    public static Error InvalidSigningKey => Error.Failure(
        code: "Auth.InvalidSigningKey",
        description: "The JWT signing key is invalid or not configured.");

    public static Error KeyGenerationFailed => Error.Failure(
        code: "Auth.KeyGenerationFailed",
        description: "Failed to generate cryptographic keys.");

    public static Error TokenGenerationFailed => Error.Failure(
        code: "Auth.TokenGenerationFailed",
        description: "Failed to generate authentication token.");

    public static Error ConcurrentLoginDetected => Error.Forbidden(
        code: "Auth.ConcurrentLoginDetected",
        description: "A new login was detected from another device. This session has been terminated.");

    /// <summary>
    /// The session is older than <c>TwoFactor:ReauthenticationMaxAgeMinutes</c>, or
    /// it has no session row to measure, so what needs a recent proof of who is asking
    /// (a change to two-factor authentication, an administrator's act that cannot be taken
    /// back) first asks the user to sign in again. Forbidden, never Unauthorized: a 401
    /// makes the client refresh the token and replay the request, and a refreshed
    /// token belongs to the same old session.
    /// </summary>
    public static readonly Error ReauthenticationRequired = Error.Forbidden(
        code: "Auth.ReauthenticationRequired",
        description: "For your security, this needs you to confirm it's you.");

    /// <summary>
    /// An account that administers the platform and whose only usable second factor is a
    /// passkey signs in with that passkey alone (D-S20-4 (ii-s)): every other way in refuses it
    /// once its own proof succeeded — the password, a provider, an emailed code, the recovery
    /// entries and the second step. Forbidden: the proof was right, the door is not this one.
    /// </summary>
    public static readonly Error PasskeyRequired = Error.Forbidden(
        code: "Auth.PasskeyRequired",
        description: "This account signs in with its passkey. Use your passkey to continue.");

    public static Error InvalidClient => Error.Validation(
        code: "Auth.InvalidClient",
        description: "Client authentication failed, or the client_id is unknown or the application is inactive.");

    public static Error UnsupportedResponseType => Error.Validation(
        code: "Auth.UnsupportedResponseType",
        description: "Only the 'code' response type is supported.");

    public static Error InvalidRedirectUri => Error.Validation(
        code: "Auth.InvalidRedirectUri",
        description: "The redirect_uri is not registered for this application.");

    public static Error MissingCodeChallenge => Error.Validation(
        code: "Auth.MissingCodeChallenge",
        description: "PKCE is required: a code_challenge must be provided.");

    public static Error UnsupportedCodeChallengeMethod => Error.Validation(
        code: "Auth.UnsupportedCodeChallengeMethod",
        description: "Only the 'S256' code challenge method is supported.");

    public static Error AuthorizationCodeInvalid => Error.Validation(
        code: "Auth.AuthorizationCodeInvalid",
        description: "The authorization code is invalid, expired, or already used.");

    public static Error PkceVerificationFailed => Error.Validation(
        code: "Auth.PkceVerificationFailed",
        description: "The code_verifier does not match the code_challenge.");

    public static Error UnsupportedGrantType => Error.Validation(
        code: "Auth.UnsupportedGrantType",
        description: "The grant_type is not supported by the token endpoint.");

    /// <summary>
    /// A token-exchange request names a token type this server does not exchange, or sends an
    /// actor token (RFC 8693 §2.2.2, <c>unsupported_token_type</c>; OI-293): only an access token
    /// is taken as the subject token and issued, and the acting client is the one that
    /// authenticated, never a second token.
    /// </summary>
    public static readonly Error UnsupportedTokenType = Error.Validation(
        code: "Auth.UnsupportedTokenType",
        description: "Only an access token can be exchanged, for an access token, and without an actor token.");

    /// <summary>
    /// A machine client asked for a scope outside the machine scopes (RFC 6749 §5.2,
    /// <c>invalid_scope</c>). Answered only after the client authenticated.
    /// </summary>
    public static readonly Error InvalidScope = Error.Validation(
        code: "Auth.InvalidScope",
        description: "The requested scope is unknown.");

    /// <summary>
    /// The token request's <c>resource</c> does not name the application's resource address, or
    /// names more than one (RFC 8707 §2, <c>invalid_target</c>; OI-293 P1). Nothing is spent: the
    /// code stays unused and the refresh token as it was.
    /// </summary>
    public static readonly Error InvalidTarget = Error.Validation(
        code: "Auth.InvalidTarget",
        description: "The requested resource is not this application's resource.");

    /// <summary>
    /// The token-exchange grant (OI-293 P5): the person behind the subject token never agreed, on
    /// the consent page, that the acting application may act for them. They must sign in to it
    /// again and agree. Answered after the person's own checks and before any read of the target,
    /// so it says nothing about which applications exist or are open.
    /// </summary>
    public static readonly Error DelegationConsentRequired = Error.Validation(
        code: "Auth.DelegationConsentRequired",
        description: "The person has not agreed that this application acts for them. They must sign in to it again and agree.");

    // Request-validation rules (ADR 0001): validators declare these with
    // WithErrorCode, and the validation behavior carries the offending property.

    public static readonly Error RefreshTokenRequired = Error.Validation(
        code: "Auth.RefreshTokenRequired",
        description: "Refresh token is required.");

    public static readonly Error TokenRequired = Error.Validation(
        code: "Auth.TokenRequired",
        description: "Token is required.");
}
