using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Authentication;

namespace Auth_API.Tests.Helpers;

/// <summary>
/// A real store, not a mock. Moq can tell you a method was called; only a list
/// can tell you how many rows a user would actually see.
/// </summary>
internal sealed class InMemoryLoginAttempts : ILoginAttemptRepository
{
    public List<LoginAttempt> Rows { get; } = [];

    public Task CreateAsync(LoginAttempt attempt, CancellationToken cancellationToken)
    {
        Rows.Add(attempt);
        return Task.CompletedTask;
    }

    public Task<Guid?> ResolveTwoFactorCeremonyAsync(
        Guid challengeId, bool succeeded, string? failureReason,
        string? ipAddress, string? userAgent, CancellationToken cancellationToken) =>
        Settle(r => r.TwoFactorChallengeId == challengeId && !r.IsSuccess && r.FailureReason is null,
            succeeded, failureReason, ipAddress, userAgent);

    public Task<Guid?> SettleHeldSignInAsync(
        Guid attemptId, bool succeeded, string? failureReason,
        string? ipAddress, string? userAgent, CancellationToken cancellationToken) =>
        Settle(r => r.Id == attemptId && !r.IsSuccess && r.FailureReason == LoginFailureReasons.PasswordChangeRequired,
            succeeded, failureReason, ipAddress, userAgent);

    private Task<Guid?> Settle(
        Func<LoginAttempt, bool> waits, bool succeeded, string? failureReason, string? ipAddress, string? userAgent)
    {
        // Mirrors the SQL: only a row that still waits is touched, so a repeat is a no-op.
        // On a success the settling request's address and agent (each when it
        // has one) replace the opening request's; a refusal moves neither. The
        // settled row's id comes back (S25, AD6), and nothing when no row was open.
        var open = Rows.SingleOrDefault(waits);

        if (open is null)
        {
            return Task.FromResult<Guid?>(null);
        }

        Rows[Rows.IndexOf(open)] = new LoginAttempt(
            open.Id, open.UserId, open.Email.Value,
            succeeded, succeeded ? null : failureReason,
            succeeded ? ipAddress ?? open.IpAddress : open.IpAddress,
            succeeded ? userAgent ?? open.UserAgent : open.UserAgent,
            open.Location, open.AttemptedAt,
            open.ApplicationId, open.TwoFactorChallengeId);

        return Task.FromResult<Guid?>(open.Id);
    }

    public Task<IReadOnlyList<SignInHistoryEntry>> GetSignInHistoryAsync(
        Guid userId, int count, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Not exercised by these tests.");

    public Task<bool> HasReachedSourceFailureCeilingAsync(
        Guid userId, string ipAddress, int maxFailedAttempts, TimeSpan window, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Not exercised by these tests.");

    public Task<bool> HasSucceededFromAsync(
        Guid userId, string? ipAddress, string? deviceId, TimeSpan lookback, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Not exercised by these tests.");

    public Task<int> CleanupOldAttemptsAsync(DateTime olderThan, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Not exercised by these tests.");
}
