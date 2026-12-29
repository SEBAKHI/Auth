using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.ReadModels.Authentication;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;

namespace Auth_API.Tests.Helpers;

/// <summary>
/// The RefreshTokens table as the Dapper repository changes it, for the OI-154
/// timelines that follow a refresh chain across a re-sign-in. Reads hand out
/// copies, as Dapper does, so a handler that revokes the entity it read changes
/// nothing until it writes. Each write applies the conditions its SQL applies
/// (pinned by <c>RefreshTokenRepositorySqlGuardTests</c>).
/// </summary>
internal sealed class InMemoryRefreshTokenRepository : IRefreshTokenRepository
{
    private readonly Dictionary<Guid, RefreshToken> _rows = [];

    /// <summary>The sessions whose rows have ended: no token of one is rotated or added (OI-114).</summary>
    public HashSet<Guid> EndedSessions { get; } = [];

    /// <summary>The stored state of every row.</summary>
    public IReadOnlyCollection<RefreshToken> Rows => _rows.Values;

    /// <summary>Stores a row directly.</summary>
    public void Seed(RefreshToken token) => _rows[token.Id] = Copy(token);

    /// <summary>The stored row with this hash.</summary>
    public RefreshToken ByHash(string tokenHash) => _rows.Values.Single(r => r.TokenHash == tokenHash);

    public Task<RefreshToken?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(_rows.TryGetValue(id, out var row) ? Copy(row) : null);

    public Task<RefreshToken?> GetByTokenHashAsync(CredentialHashCandidates candidates, CancellationToken cancellationToken) =>
        Task.FromResult(_rows.Values.FirstOrDefault(r => candidates.Contains(r.TokenHash)) is { } row ? Copy(row) : null);

    public Task<RefreshToken?> GetByStoredTokenHashAsync(StoredCredentialHash storedHash, CancellationToken cancellationToken) =>
        Task.FromResult(_rows.Values.FirstOrDefault(r => r.TokenHash == storedHash.Value) is { } row ? Copy(row) : null);

    public Task UpdateAsync(RefreshToken token, CancellationToken cancellationToken)
    {
        _rows[token.Id] = Copy(token);
        return Task.CompletedTask;
    }

    // The session's row first; UPDATE … WHERE [Id] = @Id AND [RevokedAt] IS NULL; then the INSERT, in one
    // transaction.
    public Task<RefreshRotationOutcome> TryRotateAsync(RefreshToken revokedOld, RefreshToken replacement, CancellationToken cancellationToken)
    {
        if (!SessionIsLive(replacement))
        {
            return Task.FromResult(RefreshRotationOutcome.SessionEnded);
        }

        if (!_rows.TryGetValue(revokedOld.Id, out var stored) || stored.IsRevoked)
        {
            return Task.FromResult(RefreshRotationOutcome.AlreadyRevoked);
        }

        Insert(replacement);
        _rows[revokedOld.Id] = Copy(revokedOld);
        return Task.FromResult(RefreshRotationOutcome.Rotated);
    }

    public Task<bool> TryCreateSiblingAsync(RefreshToken sibling, CancellationToken cancellationToken)
    {
        if (!SessionIsLive(sibling))
        {
            return Task.FromResult(false);
        }

        Insert(sibling);
        return Task.FromResult(true);
    }

    // IX_RefreshTokens_TokenHash is unique.
    private void Insert(RefreshToken token)
    {
        if (_rows.Values.Any(r => r.TokenHash == token.TokenHash))
        {
            throw new InvalidOperationException("Cannot insert duplicate key row with unique index 'IX_RefreshTokens_TokenHash'.");
        }

        _rows[token.Id] = Copy(token);
    }

    private bool SessionIsLive(RefreshToken token) =>
        token.SessionId is { } sessionId && !EndedSessions.Contains(sessionId);

    // UPDATE … WHERE [SessionId] = @SessionId AND [RevokedAt] IS NULL
    public Task RevokeBySessionIdAsync(Guid sessionId, Guid? revokedBy, string reason, CancellationToken cancellationToken)
    {
        foreach (var row in _rows.Values.Where(r => r.SessionId == sessionId && !r.IsRevoked).ToList())
        {
            var revoked = Copy(row);
            revoked.Revoke(revokedBy, reason);
            _rows[row.Id] = revoked;
        }

        return Task.CompletedTask;
    }

    // SELECT … WHERE [SessionId] = @SessionId AND [RevokedAt] IS NULL AND [ExpiresAt] > GETUTCDATE()
    public Task<bool> HasLiveTokenInSessionAsync(Guid sessionId, CancellationToken cancellationToken) =>
        Task.FromResult(_rows.Values.Any(r => r.SessionId == sessionId && !r.IsRevoked && !r.IsExpired()));

    // UPDATE … SET [IdpSessionId] = @To WHERE [IdpSessionId] = @From AND [UserId] = @UserId AND [RevokedAt] IS NULL
    public Task<int> RelinkIdpSessionAsync(
        Guid userId, Guid fromIdpSessionId, Guid toIdpSessionId, CancellationToken cancellationToken)
    {
        var moved = _rows.Values
            .Where(r => r.IdpSessionId == fromIdpSessionId && r.UserId == userId && !r.IsRevoked)
            .ToList();

        foreach (var row in moved)
        {
            _rows[row.Id] = Copy(row, toIdpSessionId);
        }

        return Task.FromResult(moved.Count);
    }

    // As RelinkIdpSessionAsync, AND [ApplicationId] IS NOT NULL (OI-155).
    public Task<int> RelinkApplicationChainsAsync(
        Guid userId, Guid fromIdpSessionId, Guid toIdpSessionId, CancellationToken cancellationToken)
    {
        var moved = _rows.Values
            .Where(r => r.IdpSessionId == fromIdpSessionId && r.UserId == userId && r.ApplicationId.HasValue && !r.IsRevoked)
            .ToList();

        foreach (var row in moved)
        {
            _rows[row.Id] = Copy(row, toIdpSessionId);
        }

        return Task.FromResult(moved.Count);
    }

    // SELECT … WHERE [UserId] = @UserId AND [IdpSessionId] = @IdpSessionId AND [RevokedAt] IS NULL
    public Task<IReadOnlyList<RefreshToken>> GetLiveByIdpSessionAsync(
        Guid userId, Guid idpSessionId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<RefreshToken>>(_rows.Values
            .Where(r => r.UserId == userId && r.IdpSessionId == idpSessionId && !r.IsRevoked)
            .Select(r => Copy(r))
            .ToList());

    // sp_RevokeAllUserTokens: every live token of the user, counted (OI-171: the reuse cascade),
    // and the sessions of the unexpired ones (OI-155 PR B2; this table holds no session rows).
    public Task<UserTokenRevocation> RevokeAllForUserAsync(Guid userId, Guid? revokedBy, string reason, CancellationToken cancellationToken)
    {
        var live = _rows.Values.Where(r => r.UserId == userId && !r.IsRevoked).ToList();
        foreach (var row in live)
        {
            var revoked = Copy(row);
            revoked.Revoke(revokedBy, reason);
            _rows[row.Id] = revoked;
        }

        var sessions = SessionEnded.EachOnce(live
            .Where(r => r.SessionId.HasValue && !r.IsExpired())
            .Select(r => new SessionEnded(r.SessionId!.Value, r.ApplicationId)));
        return Task.FromResult(new UserTokenRevocation(live.Count, sessions));
    }

    // The same, and the person's browsers, which this table does not hold.
    public Task<UserTokenRevocation> RevokeAllWithBrowsersAsync(
        Guid userId, CredentialHashCandidates? exceptIdpSession, Guid? revokedBy, string reason, CancellationToken cancellationToken) =>
        RevokeAllForUserAsync(userId, revokedBy, reason, cancellationToken);

    public Task RevokeByDeviceAsync(Guid userId, string deviceInfo, Guid? revokedBy, string reason, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Not part of the OI-154 timelines.");

    public Task<IReadOnlyList<Guid>> RevokeAllForApplicationAsync(Guid applicationId, Guid? revokedBy, string reason, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Not part of the OI-154 timelines.");

    public Task<IReadOnlyList<Guid>> RevokeForUserAndApplicationAsync(Guid userId, Guid applicationId, Guid? revokedBy, string reason, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Not part of the OI-154 timelines.");

    public Task<IReadOnlyList<RefreshToken>> GetActiveTokensForUserAsync(Guid userId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Not part of the OI-154 timelines.");

    public Task<int> CleanupExpiredAsync(DateTime olderThanUtc, int batchSize, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Not part of the OI-154 timelines.");

    private static RefreshToken Copy(RefreshToken row, Guid? idpSessionId = null) =>
        TestHelpers.CreateRefreshToken(
            id: row.Id,
            userId: row.UserId,
            tokenHash: row.TokenHash,
            jwtId: row.JwtId,
            applicationId: row.ApplicationId,
            deviceInfo: row.DeviceInfo,
            ipAddress: row.IpAddress,
            createdAt: row.CreatedAt,
            expiresAt: row.ExpiresAt,
            revokedAt: row.RevokedAt,
            revokedBy: row.RevokedBy,
            replacedByTokenHash: row.ReplacedByTokenHash,
            reasonRevoked: row.ReasonRevoked,
            sessionId: row.SessionId,
            scope: row.Scope,
            idpSessionId: idpSessionId ?? row.IdpSessionId,
            requiresClientAuthentication: row.RequiresClientAuthentication);
}
