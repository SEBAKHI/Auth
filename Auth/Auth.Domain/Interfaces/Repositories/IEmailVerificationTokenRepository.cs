using Auth.Domain.Entities;
using ErrorOr;

namespace Auth.Domain.Interfaces.Repositories;

/// <summary>
/// Repository interface for email verification token operations.
/// </summary>
public interface IEmailVerificationTokenRepository
{
    /// <summary>
    /// Gets the most recent valid token for a user.
    /// </summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The most recent valid token if found, null otherwise.</returns>
    Task<EmailVerificationToken?> GetValidTokenForUserAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Creates a new email verification token.
    /// </summary>
    /// <param name="token">The token to create.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task CreateAsync(EmailVerificationToken token, CancellationToken cancellationToken);

    /// <summary>
    /// Stores a token unless the user has a live one: unused, unexpired and with attempts left. One step decides and
    /// stores, so requests that arrive together make one code.
    /// </summary>
    /// <param name="token">The token to store.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True when this token was stored; false when a live one stands and nothing was written.</returns>
    Task<bool> TryCreateAsync(EmailVerificationToken token, CancellationToken cancellationToken);

    /// <summary>
    /// Reserves one verification attempt on a token before its code is checked,
    /// under the number the account may take in a day and the token's own cap;
    /// the cap, the expiry and single use are conditions of the statement that counts.
    /// </summary>
    /// <param name="token">The token.</param>
    /// <param name="maxWrongPerDay">How many wrong codes the account may take in 24 hours, across its tokens.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The attempt count including this reservation; <c>EmailVerification.WrongCodeLimitReached</c> once the
    /// account's 24 hours are full; <c>EmailVerification.InvalidOrExpiredOtp</c> when the token is used, expired or
    /// out of attempts.
    /// </returns>
    Task<ErrorOr<int>> TryReserveAttemptAsync(EmailVerificationToken token, int maxWrongPerDay, CancellationToken cancellationToken);

    /// <summary>
    /// Consumes a token whose code matched, giving back the attempt that matched.
    /// </summary>
    /// <param name="tokenId">The token ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// True if this call consumed the token; false if it was already used, in
    /// which case the caller must act on nothing.
    /// </returns>
    Task<bool> TryConsumeAsync(Guid tokenId, CancellationToken cancellationToken);

    /// <summary>
    /// Invalidates all unused tokens for a user.
    /// </summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task InvalidateAllForUserAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the count of tokens created for an email in a time window (for rate limiting).
    /// </summary>
    /// <param name="email">The email address.</param>
    /// <param name="window">The time window to check.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of tokens created in the window.</returns>
    Task<int> GetRecentTokenCountAsync(string email, TimeSpan window, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes at most <paramref name="batchSize"/> rows that fell out of use
    /// before <paramref name="olderThanUtc"/>, and reports how many went.
    /// </summary>
    /// <remarks>
    /// One bounded batch per call, deliberately. The caller loops, which keeps
    /// the row count of a single statement below the ~5000 locks at which SQL
    /// Server escalates to a table lock, and keeps each batch in its own implicit
    /// transaction so the log can be truncated between them. An unbounded DELETE
    /// over a table that accumulated for months would hold both.
    /// <para>
    /// The cutoff is passed in rather than computed here so every table is swept
    /// against one clock — the application's — instead of each statement reading
    /// the database server's.
    /// </para>
    /// </remarks>
    /// <returns>Rows deleted; a value below <paramref name="batchSize"/> means the table is drained.</returns>
    Task<int> CleanupExpiredAsync(DateTime olderThanUtc, int batchSize, CancellationToken cancellationToken);
}
