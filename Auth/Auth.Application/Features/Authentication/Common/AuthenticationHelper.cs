using Auth.Application.Configuration;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;

namespace Auth.Application.Features.Authentication.Common;

/// <summary>
/// Shared helper methods for authentication handlers.
/// </summary>
internal static class AuthenticationHelper
{
    /// <summary>
    /// How far back a successful sign-in from an address still counts as "the
    /// owner's own network". Thirty days covers a monthly-travel cadence without
    /// keeping a coffee-shop address familiar forever.
    /// </summary>
    internal static readonly TimeSpan FamiliarSourceLookback = TimeSpan.FromDays(30);

    /// <summary>
    /// Whether the caller is a familiar source for this account: a network (an IPv4
    /// address or an IPv6 /64, OI-326 PR E) it has signed in from within
    /// <see cref="FamiliarSourceLookback"/>, or a
    /// device it holds a session on. A lock raised by strangers' wrong passwords
    /// exists to stop the strangers, not the owner — so a familiar source may
    /// still attempt, bounded by its own per-source failure ceiling.
    /// </summary>
    internal static Task<bool> IsFamiliarSourceAsync(
        ILoginAttemptRepository loginAttempts,
        Guid userId,
        string? ipAddress,
        string? deviceId,
        CancellationToken cancellationToken)
        => loginAttempts.HasSucceededFromAsync(userId, ipAddress, deviceId, FamiliarSourceLookback, cancellationToken);

    /// <summary>
    /// Whether this address's network has given this account
    /// <see cref="PasswordSettings.MaxFailedAttempts"/> wrong passwords within one
    /// lockout window, or its IPv6 /48 fifty times that (OI-326 PR E): the per-source
    /// ceiling, checked before the password hash runs. It bounds the familiar-source
    /// door per network, and it is the only bound per account on an account pending
    /// deletion, which is never locked. No address (proxy-less tests, odd clients)
    /// means nothing to attribute to.
    /// </summary>
    internal static async Task<bool> IsSourceCeilingReachedAsync(
        ILoginAttemptRepository loginAttempts,
        PasswordSettings passwordSettings,
        Guid userId,
        string? ipAddress,
        CancellationToken cancellationToken)
    {
        if (ipAddress is null)
        {
            return false;
        }

        return await loginAttempts.HasReachedSourceFailureCeilingAsync(
            userId, ipAddress, passwordSettings.MaxFailedAttempts, passwordSettings.LockoutDuration, cancellationToken);
    }

    /// <summary>
    /// Confirms the account's address when its mailbox was just proven for the first time: by a
    /// sign-in code or a reset link mailed to it, or by a provider that verified it. The three
    /// confirm through here, so they mean the same. The verification code has its own endpoint, and
    /// recovering an account that waits for deletion confirms nothing: its next sign-in does.
    /// </summary>
    /// <remarks>
    /// It confirms and touches nothing else. The password stays, whoever set it (owner, 2026-12-21,
    /// reversing D-215-5): a sign-up proves its address before it sets a password, so a password on
    /// an unproven address is one an administrator chose. Only the change they may ask for at the
    /// first sign-in replaces it, and that is one redirect no request enforces (OI-318). What stays
    /// open, known and accepted: an account that signed up before verify-first, never confirmed,
    /// with someone else's address.
    /// </remarks>
    /// <param name="provenBy">What proved the mailbox, for the log line.</param>
    internal static async Task ConfirmAddressAsync(
        IUserRepository users, User user, string provenBy, ILogger logger, CancellationToken cancellationToken)
    {
        if (user.EmailConfirmed)
        {
            return;
        }

        await users.ConfirmEmailAsync(user.Id, user.Id, cancellationToken);
        user.ConfirmEmail(user.Id);

        logger.LogInformation("Address of user {UserId} confirmed by {Proof}", user.Id, provenBy);
    }

    /// <summary>
    /// Checks whether the user's account status allows login: an error for Inactive or Pending.
    /// A Locked status passes on to the lock rules that follow, which ask <see cref="User.LockKind(DateTime)"/>.
    /// </summary>
    internal static ErrorOr<Success> CheckAccountStatus(User user) => CheckAccountStatus(user.Status);

    /// <inheritdoc cref="CheckAccountStatus(User)"/>
    internal static ErrorOr<Success> CheckAccountStatus(UserStatus status)
    {
        return status switch
        {
            UserStatus.Inactive => UserErrors.AccountInactive,
            UserStatus.Pending => UserErrors.AccountPending,
            _ => Result.Success
        };
    }

}
