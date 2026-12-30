using Auth.Domain.Entities;
using ErrorOr;

namespace Auth.Domain.Interfaces.Repositories;

/// <summary>
/// Repository interface for deletion re-authentication OTPs.
/// </summary>
public interface IAccountDeletionVerificationRepository
{
    /// <summary>
    /// Stores a code unless the account has a live one: unused, unexpired and with attempts left. One step decides and
    /// stores, so requests that arrive together make one code.
    /// </summary>
    /// <param name="verification">The code to store.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True when this code was stored; false when a live one stands and nothing was written.</returns>
    Task<bool> TryCreateAsync(AccountDeletionVerification verification, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the account's live code: unused, unexpired and with attempts left; the newest, should there be several.
    /// </summary>
    /// <param name="userId">The account.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The live code, or null when there is none.</returns>
    Task<AccountDeletionVerification?> GetLiveAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Reserves one attempt on a code before it is compared, under the number the account may take in a day and the
    /// code's own cap; the cap, the expiry and single use are conditions of the statement that counts.
    /// </summary>
    /// <param name="verification">The code.</param>
    /// <param name="maxWrongPerDay">How many wrong codes the account may take in 24 hours, across its codes.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The attempt count including this reservation; <c>EmailVerification.WrongCodeLimitReached</c> once the
    /// account's 24 hours are full; <c>EmailVerification.InvalidOrExpiredOtp</c> when the code is used, expired or
    /// out of attempts.
    /// </returns>
    Task<ErrorOr<int>> TryReserveAttemptAsync(
        AccountDeletionVerification verification, int maxWrongPerDay, CancellationToken cancellationToken);

    /// <summary>
    /// Consumes a code that matched, giving back the attempt that matched.
    /// </summary>
    /// <param name="verificationId">The verification ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// True if this call consumed the code; false if it was already used, in which case the caller must act on nothing.
    /// </returns>
    Task<bool> TryConsumeAsync(Guid verificationId, CancellationToken cancellationToken);

    /// <summary>
    /// Ends every unused code of the account; the wrong codes they took stay counted.
    /// </summary>
    /// <param name="userId">The account.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task InvalidateAllForUserAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the count of codes created for an account in a time window (for
    /// issuance rate limiting).
    /// </summary>
    /// <param name="userId">The account.</param>
    /// <param name="window">The time window to check.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<int> GetRecentCountAsync(Guid userId, TimeSpan window, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the codes that expired more than a day ago, used or not (retention sweep), and returns how many were
    /// deleted. Until then the count of the account's day reads them (<see cref="TryReserveAttemptAsync"/>).
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<int> DeleteExpiredAsync(CancellationToken cancellationToken);
}
