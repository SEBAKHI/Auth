using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Auth.Sdk.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auth.Sdk.TokenManagement;

/// <summary>
/// HTTP message handler that transparently refreshes expired access tokens.
/// Follows the same pattern as Microsoft MSAL and Auth0 SDKs.
/// </summary>
/// <remarks>
/// <para>
/// What the token store holds decides. A token near its expiry is refreshed first, and the request
/// then carries what the store holds, for as long as that has not expired: the new token, or the one
/// that was there when the refresh failed. The store is emptied only by an answer after which its
/// refresh token never works again, and a store the application emptied stays empty.
/// </para>
/// <para>
/// A refresh that has begun is finished, whoever began it. The AuthSystem replaces the refresh token
/// before its answer arrives, so a request that is given up meanwhile ends at once, and its refresh
/// still stores the new pair for the next one.
/// </para>
/// <para>
/// A token can be refused before it expires: its signing key was withdrawn, or its session ended.
/// So a 401 is answered by one refresh whatever the token's expiry says (SDK 2.1), once per refused
/// value: concurrent requests refused on the same token share one refresh, a refused token whose
/// refresh produced nothing is not refreshed again for a refusal, and a token that a forced refresh
/// produced is not force-refreshed again until a request with it succeeds (<see cref="ForcedRefreshGuard"/>).
/// </para>
/// </remarks>
public class TokenRefreshHandler : DelegatingHandler
{
    private static readonly SemaphoreSlim RefreshLock = new(1, 1);
    private static readonly TimeSpan RefreshLockWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The refusals after which the refresh token can never work again, by their code: a copy of the
    /// list the AuthSystem goes by itself, held equal to it by a test. Any other failure (a rate limit,
    /// an outage, an answer without one of these codes) says nothing about the session, so the pair stays.
    /// </summary>
    internal static readonly IReadOnlyList<string> FinalRefreshRejections =
    [
        "Auth.TokenRevoked",
        "Auth.RefreshTokenRevoked",
        "Auth.RefreshTokenNotFound",
        "Auth.RefreshTokenExpired",
        "User.NotFound",
        "User.AccountLocked",
        "User.AccountLockedUntil",
    ];

    private readonly ITokenStore _tokenStore;
    private readonly AuthSystemOptions _options;
    private readonly ILogger<TokenRefreshHandler> _logger;
    private readonly ForcedRefreshGuard _forcedRefreshes;
    private readonly Func<HttpClient> _refreshClient;

    /// <summary>
    /// For a handler built by hand. The one <c>AddAuthSystemAuthentication</c> registers shares its
    /// forced-refresh guard with every other handler of the container; this one keeps its own.
    /// </summary>
    public TokenRefreshHandler(
        ITokenStore tokenStore,
        IOptions<AuthSystemOptions> options,
        ILogger<TokenRefreshHandler> logger)
        : this(tokenStore, options, logger, new ForcedRefreshGuard())
    {
    }

    internal TokenRefreshHandler(
        ITokenStore tokenStore,
        IOptions<AuthSystemOptions> options,
        ILogger<TokenRefreshHandler> logger,
        ForcedRefreshGuard forcedRefreshes,
        Func<HttpClient>? refreshClient = null)
    {
        _tokenStore = tokenStore;
        _options = options.Value;
        _logger = logger;
        _forcedRefreshes = forcedRefreshes;
        _refreshClient = refreshClient ?? (() => new HttpClient { BaseAddress = new Uri(_options.BaseUrl) });
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (!_options.EnableAutoRefresh)
        {
            return await base.SendAsync(request, cancellationToken);
        }

        var tokens = await _tokenStore.GetAsync(cancellationToken);
        if (tokens is null)
        {
            return await base.SendAsync(request, cancellationToken);
        }

        // Proactive refresh: if token is near expiry, refresh before sending
        var buffer = TimeSpan.FromSeconds(_options.RefreshBufferSeconds);
        if (DateTimeOffset.UtcNow.Add(buffer) >= tokens.ExpiresAt)
        {
            await TryRefreshAsync(expired: DateTimeOffset.UtcNow >= tokens.ExpiresAt, cancellationToken);

            // Whatever became of the refresh, the store decides: the new token, the one that was there
            // for as long as it is good, or none when the session has ended or the application signed out.
            tokens = await _tokenStore.GetAsync(cancellationToken);
            if (tokens is null || DateTimeOffset.UtcNow >= tokens.ExpiresAt)
            {
                return await base.SendAsync(request, cancellationToken);
            }
        }

        // Attach the access token
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);

        var response = await base.SendAsync(request, cancellationToken);

        // Reactive refresh: the token this request carried was refused. Replace it once, and retry.
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            var replacement = await ReplaceRefusedAsync(tokens.AccessToken, cancellationToken);
            if (replacement is null)
            {
                return response;
            }

            // Retry the request with the new token
            response.Dispose();
            var retryRequest = await CloneRequestAsync(request);
            retryRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", replacement.AccessToken);
            var retried = await base.SendAsync(retryRequest, cancellationToken);
            if (retried.IsSuccessStatusCode)
            {
                _forcedRefreshes.Succeeded(replacement.AccessToken);
            }

            return retried;
        }

        if (response.IsSuccessStatusCode)
        {
            _forcedRefreshes.Succeeded(tokens.AccessToken);
        }

        return response;
    }

    /// <summary>
    /// The token to retry with after <paramref name="refused"/> was refused, or null when there is
    /// none: the stored token when another request already replaced the refused one, otherwise a
    /// refreshed one, whatever the refused token's expiry says.
    /// </summary>
    private async Task<TokenSet?> ReplaceRefusedAsync(string refused, CancellationToken cancellationToken)
    {
        if (!await RefreshLock.WaitAsync(RefreshLockWait, cancellationToken))
        {
            _logger.LogWarning("Token refresh lock timeout — the refused token is not refreshed");
            return await StoredInsteadOfAsync(refused, cancellationToken);
        }

        return await ReplaceUnderLockAsync(refused).WaitAsync(cancellationToken);
    }

    /// <summary>
    /// The part of <see cref="ReplaceRefusedAsync"/> that holds <see cref="RefreshLock"/>. It takes no
    /// cancellation token, runs to its end and gives the lock back itself: the caller may have left.
    /// </summary>
    private async Task<TokenSet?> ReplaceUnderLockAsync(string refused)
    {
        try
        {
            var current = await _tokenStore.GetAsync();
            if (string.IsNullOrEmpty(current?.RefreshToken))
            {
                return null;
            }

            // Another request was refused on the same token and replaced it while this one waited.
            if (!string.Equals(current.AccessToken, refused, StringComparison.Ordinal))
            {
                return current;
            }

            // A forced refresh produced this token and it was refused too: the refusal is not about
            // its age, and refreshing again would spend a refresh on every request.
            if (_forcedRefreshes.IsUnproven(refused))
            {
                _logger.LogWarning("A refreshed access token was refused again; it is not refreshed until a request with it succeeds");
                return null;
            }

            // Its forced refresh already produced nothing: one per refused value. The refresh at
            // the token's expiry takes over.
            if (_forcedRefreshes.RefreshFailedFor(refused))
            {
                return null;
            }

            if (await RefreshAsync(current.RefreshToken) is { } produced)
            {
                _forcedRefreshes.Produced(produced);
            }
            else
            {
                _forcedRefreshes.RefreshFailed(refused);
            }

            return await StoredInsteadOfAsync(refused);
        }
        finally
        {
            RefreshLock.Release();
        }
    }

    /// <summary>The stored pair when its access token is another than <paramref name="refused"/>, otherwise null.</summary>
    private async Task<TokenSet?> StoredInsteadOfAsync(string refused, CancellationToken cancellationToken = default)
    {
        var stored = await _tokenStore.GetAsync(cancellationToken);
        return stored is not null && !string.Equals(stored.AccessToken, refused, StringComparison.Ordinal)
            ? stored
            : null;
    }

    /// <summary>Refreshes the stored pair when it is still near its expiry once this request's turn comes.</summary>
    private async Task TryRefreshAsync(bool expired, CancellationToken cancellationToken)
    {
        // One refresh at a time. A request whose token is still good does not wait for the one another
        // request has begun: it goes out with what the store holds.
        if (!await RefreshLock.WaitAsync(expired ? RefreshLockWait : TimeSpan.Zero, cancellationToken))
        {
            if (expired)
            {
                _logger.LogWarning("Token refresh lock timeout — skipping refresh");
            }

            return;
        }

        await RefreshUnderLockAsync().WaitAsync(cancellationToken);
    }

    /// <summary>The part of <see cref="TryRefreshAsync"/> that holds the lock, as <see cref="ReplaceUnderLockAsync"/> does.</summary>
    private async Task RefreshUnderLockAsync()
    {
        try
        {
            // The pair the store holds now, not the one this request read before it waited: another
            // request may have spent that one's refresh token, or the application signed out.
            var current = await _tokenStore.GetAsync();
            var buffer = TimeSpan.FromSeconds(_options.RefreshBufferSeconds);
            if (!string.IsNullOrEmpty(current?.RefreshToken) && DateTimeOffset.UtcNow.Add(buffer) >= current.ExpiresAt)
            {
                await RefreshAsync(current.RefreshToken);
            }
        }
        finally
        {
            RefreshLock.Release();
        }
    }

    /// <summary>
    /// Spends <paramref name="refreshToken"/> for a new pair and stores it. Returns the access token it
    /// stored, or null when it stored none. Called only under <see cref="RefreshLock"/>, and on no caller's
    /// cancellation token: the refresh client's own timeout bounds the request, and a store its own calls.
    /// </summary>
    private async Task<string?> RefreshAsync(string refreshToken)
    {
        try
        {
            _logger.LogDebug("Refreshing access token...");

            using var httpClient = _refreshClient();
            httpClient.DefaultRequestHeaders.Add(AuthSystemConstants.GatewayTokenHeaderName, _options.GatewayToken);

            var response = await httpClient.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken });

            // The application signed out, or in again, while the answer was on its way: what the store
            // holds now stands, and this answer is about a pair it no longer holds. ITokenStore has no
            // write that depends on what it holds, so the instant between this look and the write stays.
            if (await StoreMovedOnAsync(refreshToken))
            {
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Token refresh failed with status {StatusCode}", response.StatusCode);
                var code = await AuthSystemClient.ReadProblemCodeAsync(response, CancellationToken.None);
                if (FinalRefreshRejections.Contains(code))
                {
                    await _tokenStore.ClearAsync();
                }
                return null;
            }

            var result = await response.Content.ReadFromJsonAsync<TokenRefreshResponse>();
            if (result is null)
            {
                _logger.LogWarning("Token refresh returned null response");
                return null;
            }

            await _tokenStore.SetAsync(result.AccessToken, result.RefreshToken, result.ExpiresIn);
            _logger.LogDebug("Access token refreshed successfully");

            return result.AccessToken;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to refresh access token");
            return null;
        }
    }

    /// <summary>
    /// True when the store no longer holds the pair whose refresh token was spent. A store that cannot be
    /// read counts as unmoved: that token is spent, so the answer's pair is the only one that still works.
    /// </summary>
    private async Task<bool> StoreMovedOnAsync(string spent)
    {
        try
        {
            return (await _tokenStore.GetAsync())?.RefreshToken != spent;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The token store could not be read after a refresh — taken to hold the pair it held before");
            return false;
        }
    }

    private static async Task<HttpRequestMessage> CloneRequestAsync(HttpRequestMessage original)
    {
        var clone = new HttpRequestMessage(original.Method, original.RequestUri);

        if (original.Content is not null)
        {
            var content = await original.Content.ReadAsByteArrayAsync();
            clone.Content = new ByteArrayContent(content);
            if (original.Content.Headers.ContentType is not null)
            {
                clone.Content.Headers.ContentType = original.Content.Headers.ContentType;
            }
        }

        foreach (var header in original.Headers)
        {
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        return clone;
    }
}
