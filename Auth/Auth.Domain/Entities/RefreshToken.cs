using Auth.Domain.Primitives;
using Auth.Domain.ValueObjects;

namespace Auth.Domain.Entities;

/// <summary>
/// Represents a refresh token for JWT token renewal.
/// Supports token rotation for enhanced security.
/// </summary>
public class RefreshToken : EntityBase
{
    /// <summary>
    /// Gets the ID of the user this token belongs to.
    /// </summary>
    public Guid UserId { get; private set; }

    /// <summary>
    /// Gets the HMAC-SHA256 hash of the token for secure lookups.
    /// The plain token is never stored in the database.
    /// </summary>
    public string TokenHash { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the JWT ID (jti claim) of the associated access token.
    /// </summary>
    public string JwtId { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the ID of the login session this token belongs to. Stable across
    /// token rotation so a session can be tracked and revoked as a unit.
    /// </summary>
    public Guid? SessionId { get; private set; }

    /// <summary>
    /// Gets the ID of the application this token belongs to.
    /// </summary>
    public Guid? ApplicationId { get; private set; }

    /// <summary>
    /// Gets the device/session information (user agent, device ID, etc.).
    /// </summary>
    public string? DeviceInfo { get; private set; }

    /// <summary>
    /// Gets the IP address from which the token was created.
    /// </summary>
    public string? IpAddress { get; private set; }

    /// <summary>
    /// Gets the UTC timestamp when the token was created.
    /// </summary>
    public DateTime CreatedAt { get; private set; }

    /// <summary>
    /// Gets the UTC timestamp when the token expires.
    /// </summary>
    public DateTime ExpiresAt { get; private set; }

    /// <summary>
    /// Gets the UTC timestamp when the token was revoked.
    /// </summary>
    public DateTime? RevokedAt { get; private set; }

    /// <summary>
    /// Gets the ID of the user who revoked the token.
    /// </summary>
    public Guid? RevokedBy { get; private set; }

    /// <summary>
    /// Gets the hash of the token that replaced this one (for token rotation tracking).
    /// </summary>
    public string? ReplacedByTokenHash { get; private set; }

    /// <summary>
    /// The replacement's fingerprint exactly as stored, for finding that row; null when
    /// none was recorded. Looked up as stored, never re-derived (see <see cref="StoredCredentialHash"/>).
    /// </summary>
    public StoredCredentialHash? ReplacementTokenHash =>
        string.IsNullOrEmpty(ReplacedByTokenHash) ? null : new StoredCredentialHash(ReplacedByTokenHash);

    /// <summary>
    /// Gets the reason for revocation.
    /// </summary>
    public string? ReasonRevoked { get; private set; }

    /// <summary>
    /// Gets the scopes granted to the application this token belongs to, in
    /// canonical text. Null on a platform token (no <see cref="ApplicationId"/>),
    /// and on an application token minted before scopes existed, which
    /// <see cref="NarrowGrant"/> reads as <c>openid</c>.
    /// </summary>
    public string? Scope { get; private set; }

    /// <summary>
    /// Gets the IdP session this token's chain was born from (OI-154): the one the
    /// authorize request was answered from, for an application token, or the one
    /// minted with the sign-in, for a platform token. Copied at every rotation; an
    /// accepted refresh records a use of that session (owner decision D-154-2 (b)).
    /// It never decides whether a refresh is accepted. Null on a token issued
    /// before the column existed, which records nothing. A phone app's sign-in, which
    /// no IdP session ends, names its own <see cref="SessionId"/> here
    /// (<see cref="HasFixedEnd"/>).
    /// </summary>
    public Guid? IdpSessionId { get; private set; }

    /// <summary>
    /// Gets whether this token is bound to its application's sign-in key (OI-171): a refresh of it
    /// is refused unless the request authenticates the application with <c>private_key_jwt</c>
    /// (RFC 6749 §6, RFC 9700 §4.14.2), so a copy taken from the server's token store is useless
    /// without the server's private key. Every token rotated from a bound one is bound too.
    /// False on a public client's token, and on every token written before the column.
    /// </summary>
    public bool RequiresClientAuthentication { get; private set; }

    /// <summary>
    /// Gets whether this token's chain ends at a time fixed when the person signed in (a phone
    /// app's, ADR 0010): the chain is tied to itself, its own session standing where the IdP
    /// session does. No IdP session would ever end it, so every token of it expires when the
    /// first one does. Read from the token alone, so the end holds whatever the settings say
    /// later; and a version that does not know it finds no such IdP session and refuses it.
    /// </summary>
    public bool HasFixedEnd => SessionId is not null && IdpSessionId == SessionId;

    /// <summary>
    /// Gets whether the token has been revoked.
    /// </summary>
    public bool IsRevoked => RevokedAt.HasValue;

    /// <summary>
    /// Gets whether a deliberate server-side revocation ended this token — a
    /// reuse cascade, "sign out everywhere", a lockout, or account deletion —
    /// rather than an ordinary rotation superseding it.
    ///
    /// The distinction decides whether presenting the token again is evidence
    /// of theft. A ROTATED token was spent by whoever held it, so a second
    /// presentation means two parties hold it. A token killed in bulk was never
    /// spent by its holder at all: seeing it again is the account owner's other
    /// device discovering that its session was ended elsewhere. Treating that
    /// as a fresh attack is what turned a single incident into a
    /// self-perpetuating cascade, because each innocent device triggered
    /// another mass revocation that killed whatever session the user had just
    /// signed back in to.
    ///
    /// An unknown or missing reason counts as a rotation, deliberately: the
    /// conservative default is to keep detecting, never to fall silent.
    /// </summary>
    public bool WasTerminatedInBulk =>
        IsRevoked
        && !string.IsNullOrWhiteSpace(ReasonRevoked)
        && !string.Equals(ReasonRevoked, Constants.TokenRevocationReasons.Rotated, StringComparison.Ordinal);

    /// <summary>
    /// Gets whether this token was rotated so recently that presenting it again can
    /// be the same browser whose rotation response was lost, rather than a second
    /// holder. True only for an ordinary rotation that named its replacement and
    /// happened less than <paramref name="grace"/> before <paramref name="now"/>.
    /// <para>
    /// A rotated token WITHOUT a replacement is never eligible. That is how a grace
    /// answer spends itself: it revokes the replacement with no successor, so the
    /// replacement presented again, by anyone, is reuse on its first presentation.
    /// </para>
    /// </summary>
    /// <param name="grace">The replay grace window.</param>
    /// <param name="now">The current UTC time, passed in so the rule has no clock of its own.</param>
    public bool IsWithinReplayGrace(TimeSpan grace, DateTime now) =>
        RevokedAt is { } revokedAt
        && string.Equals(ReasonRevoked, Constants.TokenRevocationReasons.Rotated, StringComparison.Ordinal)
        && !string.IsNullOrEmpty(ReplacedByTokenHash)
        && now - revokedAt < grace;

    /// <summary>
    /// Gets whether this token belongs to <paramref name="applicationId"/> AND is bound to that
    /// application's sign-in key (OI-171): the one kind of token whose presentation, together with
    /// an assertion signed by that key, proves that the caller is the application holding this
    /// person's session (OI-183). A public client's token proves only that someone holds it.
    /// </summary>
    /// <param name="applicationId">The application whose key authenticated the request.</param>
    public bool IsBoundTo(Guid applicationId) =>
        RequiresClientAuthentication && ApplicationId == applicationId;

    private RefreshToken() : base()
    {
    }

    public RefreshToken(
        Guid id,
        Guid userId,
        string tokenHash,
        string jwtId,
        Guid? sessionId,
        Guid? applicationId,
        string? deviceInfo,
        string? ipAddress,
        DateTime createdAt,
        DateTime expiresAt,
        DateTime? revokedAt,
        Guid? revokedBy,
        string? replacedByTokenHash,
        string? reasonRevoked,
        string? scope = null,
        Guid? idpSessionId = null,
        bool requiresClientAuthentication = false) : base(id)
    {
        UserId = userId;
        TokenHash = tokenHash;
        JwtId = jwtId;
        SessionId = sessionId;
        ApplicationId = applicationId;
        DeviceInfo = deviceInfo;
        IpAddress = ipAddress;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
        RevokedAt = revokedAt;
        RevokedBy = revokedBy;
        ReplacedByTokenHash = replacedByTokenHash;
        ReasonRevoked = reasonRevoked;
        Scope = scope;
        IdpSessionId = idpSessionId;
        RequiresClientAuthentication = requiresClientAuthentication;
    }

    /// <param name="scope">
    /// The canonical grant of an application token; null for a platform token.
    /// </param>
    /// <param name="requiresClientAuthentication">
    /// True to bind the token to its application's sign-in key (OI-171).
    /// </param>
    /// <param name="expiresAt">
    /// The exact expiry, in place of <paramref name="lifetime"/> from now: the end a rotated token
    /// inherits from a chain that has one (<see cref="HasFixedEnd"/>).
    /// </param>
    public static RefreshToken Create(
        Guid userId,
        string tokenHash,
        string jwtId,
        Guid? applicationId,
        TimeSpan lifetime,
        string? ipAddress,
        string? deviceInfo,
        Guid? sessionId = null,
        string? scope = null,
        Guid? idpSessionId = null,
        bool requiresClientAuthentication = false,
        DateTime? expiresAt = null)
    {
        return new RefreshToken
        {
            UserId = userId,
            TokenHash = tokenHash,
            JwtId = jwtId,
            SessionId = sessionId,
            ApplicationId = applicationId,
            DeviceInfo = deviceInfo,
            IpAddress = ipAddress,
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = expiresAt ?? DateTime.UtcNow.Add(lifetime),
            Scope = scope,
            IdpSessionId = idpSessionId,
            RequiresClientAuthentication = requiresClientAuthentication
        };
    }

    /// <summary>
    /// The grant a refresh of this application token issues: the stored grant
    /// narrowed to what the application is allowed now. It can keep or lose a
    /// scope, never gain one, so an administrator who removes a scope takes effect
    /// at the next refresh, and a widened list reaches the user only through a new
    /// authorize. A token without a stored grant is <c>openid</c> only.
    /// </summary>
    /// <param name="allowedNow">The application's allowed scopes at this refresh.</param>
    public ScopeSet NarrowGrant(ScopeSet allowedNow) =>
        ScopeSet.FromStored(Scope).Intersect(allowedNow);

    /// <summary>
    /// Checks if the token is valid (not expired and not revoked).
    /// </summary>
    public bool IsValid()
    {
        return !IsRevoked && !IsExpired();
    }

    /// <summary>
    /// Checks if the token has expired.
    /// </summary>
    public bool IsExpired()
    {
        return DateTime.UtcNow >= ExpiresAt;
    }

    /// <summary>
    /// Revokes the token.
    /// </summary>
    /// <param name="revokedBy">The ID of the user who revoked the token.</param>
    /// <param name="reason">The reason for revocation.</param>
    /// <param name="replacedByTokenHash">The hash of the new token that replaced this one (for rotation tracking).</param>
    public void Revoke(Guid? revokedBy, string reason, string? replacedByTokenHash = null)
    {
        RevokedAt = DateTime.UtcNow;
        RevokedBy = revokedBy;
        ReasonRevoked = reason;
        ReplacedByTokenHash = replacedByTokenHash;
    }

    /// <summary>
    /// Rotates the token by creating a new one and revoking this one.
    /// </summary>
    /// <param name="newTokenHash">The HMAC-SHA256 hash of the new token.</param>
    /// <param name="newJwtId">The JWT ID of the new associated access token.</param>
    /// <param name="lifetime">The lifetime of the new token.</param>
    /// <param name="ipAddress">The IP address from which the rotation was requested.</param>
    /// <param name="revokedBy">The ID of the user who initiated the rotation.</param>
    /// <returns>The new refresh token entity.</returns>
    public RefreshToken Rotate(
        string newTokenHash,
        string newJwtId,
        TimeSpan lifetime,
        string? ipAddress,
        Guid? revokedBy)
    {
        var newRefreshToken = Create(
            UserId,
            newTokenHash,
            newJwtId,
            ApplicationId,
            lifetime,
            ipAddress,
            DeviceInfo,
            SessionId,
            Scope,
            IdpSessionId);

        Revoke(revokedBy, Constants.TokenRevocationReasons.Rotated, newTokenHash);
        return newRefreshToken;
    }
}
