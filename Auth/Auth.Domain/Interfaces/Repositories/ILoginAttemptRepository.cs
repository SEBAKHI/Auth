using Auth.Domain.Entities;
using Auth.Domain.ReadModels.Authentication;

namespace Auth.Domain.Interfaces.Repositories;

/// <summary>
/// Repository interface for login attempt operations.
/// </summary>
public interface ILoginAttemptRepository
{
    /// <summary>
    /// Records a login attempt.
    /// </summary>
    Task CreateAsync(LoginAttempt attempt, CancellationToken cancellationToken);

    /// <summary>
    /// Settles an open two-factor ceremony in place, so a sign-in that spanned two
    /// requests leaves one row rather than two. Only an open row is touched, which
    /// makes a repeated call a no-op and stops a settled outcome being rewritten.
    /// On a success the row then describes the request that completed the sign-in in
    /// place of the one that opened it: the second step may come from another address
    /// or browser, and that is the one the sign-in history shows. A refused ceremony
    /// completed nothing, so its row keeps the password step's address and agent,
    /// where the password was proven. The opening address also stays on the challenge
    /// row for its own, shorter retention.
    /// </summary>
    /// <param name="challengeId">The challenge whose ceremony row should be settled.</param>
    /// <param name="succeeded">True when the second factor was accepted.</param>
    /// <param name="failureReason">Why it failed; must be null when <paramref name="succeeded"/> is true.</param>
    /// <param name="ipAddress">
    /// The settling request's client address, cut to the column, written only on a success.
    /// Null keeps the address the row was opened with: an absent answer is not a different place.
    /// </param>
    /// <param name="userAgent">
    /// The settling request's user agent, cut to the column, written only on a success. Null keeps
    /// the opening one.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The settled row's id, so the sign-in it completed can tell its own row from the
    /// account's history (S25, AD6); null when no open row matched (already settled, or
    /// never opened).
    /// </returns>
    Task<Guid?> ResolveTwoFactorCeremonyAsync(
        Guid challengeId,
        bool succeeded,
        string? failureReason,
        string? ipAddress,
        string? userAgent,
        CancellationToken cancellationToken);

    /// <summary>
    /// Settles the row of a sign-in held for a new password (OI-318), so a sign-in that
    /// completes once the password is chosen leaves one row, a success. Only a row that still
    /// waits for the password is touched. What it writes, and when, is
    /// <see cref="ResolveTwoFactorCeremonyAsync"/>'s own: that settlement, for another wait.
    /// </summary>
    /// <param name="attemptId">The held sign-in's row.</param>
    /// <param name="succeeded">True when the sign-in completed.</param>
    /// <param name="failureReason">Why it did not; must be null when <paramref name="succeeded"/> is true.</param>
    /// <param name="ipAddress">The settling request's client address, written only on a success.</param>
    /// <param name="userAgent">The settling request's user agent, written only on a success.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The settled row's id; null when the row no longer waits.</returns>
    Task<Guid?> SettleHeldSignInAsync(
        Guid attemptId,
        bool succeeded,
        string? failureReason,
        string? ipAddress,
        string? userAgent,
        CancellationToken cancellationToken);

    /// <summary>
    /// Gets a user's recent sign-in ceremonies, newest first, each carrying the
    /// number of verification codes rejected during it.
    /// </summary>
    Task<IReadOnlyList<SignInHistoryEntry>> GetSignInHistoryAsync(
        Guid userId,
        int count,
        CancellationToken cancellationToken);

    /// <summary>
    /// Whether one account has had <paramref name="maxFailedAttempts"/> wrong passwords within
    /// <paramref name="window"/> from the network of <paramref name="ipAddress"/> (an IPv4 address or an
    /// IPv6 /64), or the rate limits' second-layer multiple of that from its IPv6 /48 (OI-326 PR E). The
    /// per-source half of the lockout: a source that keeps failing is refused even when it is otherwise
    /// trusted, and changing addresses inside one network or one /48 brings no fresh allowance.
    /// </summary>
    /// <remarks>
    /// The application keeps the number and the decision: it passes <paramref name="maxFailedAttempts"/> and
    /// refuses on the answer. The repository applies the /48's multiple, because that multiple is
    /// <c>RateLimitWideLayer</c>'s, in Auth.Shared, which carries ASP.NET Core and which the application layer
    /// does not reference (P1): comparing there would need that reference or a second copy of the factor.
    /// </remarks>
    Task<bool> HasReachedSourceFailureCeilingAsync(
        Guid userId,
        string ipAddress,
        int maxFailedAttempts,
        TimeSpan window,
        CancellationToken cancellationToken);

    /// <summary>
    /// Whether this account has signed in successfully from the network of the given client
    /// address (an IPv4 address or an IPv6 /64, never the /48) within <paramref name="lookback"/>,
    /// or holds a session on the given device — a "familiar" source, which a lock raised by
    /// strangers' wrong passwords does not shut out.
    /// </summary>
    Task<bool> HasSucceededFromAsync(
        Guid userId,
        string? ipAddress,
        string? deviceId,
        TimeSpan lookback,
        CancellationToken cancellationToken);

    /// <summary>
    /// Deletes login attempts older than <paramref name="olderThan"/> and returns
    /// how many were deleted, so the retention sweep can record what it destroyed.
    /// </summary>
    Task<int> CleanupOldAttemptsAsync(DateTime olderThan, CancellationToken cancellationToken);
}
