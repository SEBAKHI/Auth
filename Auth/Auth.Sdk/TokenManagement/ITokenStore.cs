namespace Auth.Sdk.TokenManagement;

/// <summary>
/// Stores authentication tokens for the SDK's auto-refresh mechanism.
/// Default implementation is <see cref="InMemoryTokenStore"/>.
/// Implement this interface to use distributed cache or external storage.
/// </summary>
/// <remarks>
/// <para>
/// A refresh that has begun is finished even when the request that began it has left. So these methods
/// may be called without a cancellation token, after that request has ended and while a lock of the whole
/// process is held: a store does not find its person through the current request, and it bounds its own calls.
/// </para>
/// <para>
/// The refresh token a new pair replaces is spent. A pair the store fails to take is lost, and the session
/// ends at the next refresh. Two processes that share a store do not know of each other's refresh: when both
/// spend the same refresh token, the session ends as well.
/// </para>
/// </remarks>
public interface ITokenStore
{
    /// <summary>
    /// Gets the current token set.
    /// </summary>
    Task<TokenSet?> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores a new token set.
    /// </summary>
    Task SetAsync(string accessToken, string refreshToken, int expiresInSeconds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Clears all stored tokens (e.g., on logout).
    /// </summary>
    Task ClearAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Represents a set of authentication tokens with expiration metadata.
/// </summary>
public record TokenSet(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt);
