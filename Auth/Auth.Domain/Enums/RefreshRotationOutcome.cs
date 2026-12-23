namespace Auth.Domain.Enums;

/// <summary>
/// How the single write of a refresh ended. Every outcome but <see cref="Rotated"/> means nothing
/// was written.
/// </summary>
public enum RefreshRotationOutcome
{
    /// <summary>The presented token is revoked and its replacement stored, under a live session.</summary>
    Rotated = 1,

    /// <summary>The presented token was revoked first: another request rotated it, or an ending did.</summary>
    AlreadyRevoked = 2,

    /// <summary>
    /// The token's session has ended, has no row, or is not named: no token is written for it any
    /// more, and its owner signs in again.
    /// </summary>
    SessionEnded = 3
}
