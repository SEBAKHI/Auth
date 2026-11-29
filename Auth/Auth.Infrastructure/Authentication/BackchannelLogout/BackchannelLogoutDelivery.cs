using System.Net;
using System.Net.Http;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auth.Infrastructure.Authentication.BackchannelLogout;

/// <summary>What one delivery attempt came to.</summary>
public enum BackchannelLogoutOutcome
{
    /// <summary>A 2xx: the receiver took it.</summary>
    Delivered,

    /// <summary>A 4xx other than 403 and 429: the receiver refused it; not retried.</summary>
    Refused,

    /// <summary>A 403: refused, perhaps by a firewall in front of the receiver; retried once (A-D2).</summary>
    Forbidden,

    /// <summary>A network error, a timeout, a 5xx or a 429: retried while retries remain.</summary>
    Unavailable,

    /// <summary>A 3xx: never followed (§2.8: a receiver must not redirect); not retried.</summary>
    Redirected,

    /// <summary>The host resolved to an address this server does not connect to; not retried.</summary>
    AddressRefused,

    /// <summary>The token could not be signed; that notice is dropped.</summary>
    SigningFailed,
}

/// <summary>
/// Delivers one logout token, attempt by attempt (OpenID Connect Back-Channel Logout 1.0 §2.5,
/// OI-155 PR B2): a form POST of <c>logout_token</c> to the registered address, each attempt with
/// a new token (its own <c>iat</c>, <c>exp</c> and <c>jti</c>), bounded by
/// <see cref="BackchannelLogoutOptions.AttemptTimeout"/>, the response's body never read. One log
/// line per attempt (application, session, outcome, status, attempt number), never the token.
/// </summary>
/// <remarks>
/// At most <see cref="BackchannelLogoutOptions.MaxConcurrentSends"/> attempts are in flight across
/// every application: a slot is held for an attempt only, never across the wait before a retry.
/// The switch is read before every attempt, so turning it off stops retries already planned; so
/// is the application's registration (review F1), through the resolver's cache, so clearing the
/// address or switching the application off stops them too, and an attempt goes to the address
/// registered now.
/// </remarks>
public sealed class BackchannelLogoutDelivery : IDisposable
{
    /// <summary>The named client of every delivery (configured in the API's startup).</summary>
    public const string HttpClientName = "AuthSystem.BackchannelLogout";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IJwtTokenService _tokens;
    private readonly BackchannelLogoutTargetResolver _resolver;
    private readonly IOptionsMonitor<IdentityProviderSettings> _settings;
    private readonly BackchannelLogoutOptions _options;
    private readonly BackchannelLogoutCounters _counters;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<BackchannelLogoutDelivery> _logger;
    private readonly SemaphoreSlim _sendSlots;

    public BackchannelLogoutDelivery(
        IHttpClientFactory httpClientFactory,
        IJwtTokenService tokens,
        BackchannelLogoutTargetResolver resolver,
        IOptionsMonitor<IdentityProviderSettings> settings,
        BackchannelLogoutOptions options,
        BackchannelLogoutCounters counters,
        TimeProvider timeProvider,
        ILogger<BackchannelLogoutDelivery> logger)
    {
        _httpClientFactory = httpClientFactory;
        _tokens = tokens;
        _resolver = resolver;
        _settings = settings;
        _options = options;
        _counters = counters;
        _timeProvider = timeProvider;
        _logger = logger;
        _sendSlots = new SemaphoreSlim(options.MaxConcurrentSends, options.MaxConcurrentSends);
    }

    /// <summary>Whether back-channel logout is switched on now.</summary>
    public bool Enabled => _settings.CurrentValue.BackchannelLogoutEnabled;

    /// <summary>Delivers the token, retrying as the outcome allows; throws only on shutdown or when re-reading the application's registration fails (review F1), which <c>BackchannelLogoutSender.RunLaneAsync</c> catches and logs.</summary>
    public async Task DeliverAsync(BackchannelLogoutTarget target, CancellationToken stoppingToken)
    {
        // Two budgets, kept apart: a 403 retry never spends one of the retries an unavailable
        // receiver gets, and an earlier unavailable answer never takes the 403 its one retry.
        var unavailableRetries = 0;
        var forbiddenRetried = false;

        for (var attempt = 1; ; attempt++)
        {
            if (!Enabled)
            {
                // Skipped, not lost: switching off is the rollback (review F5).
                _counters.Skipped(target.ApplicationId);
                if (_counters.FirstThisInterval(BackchannelLogoutCounters.Kinds.SwitchedOff, null))
                {
                    _logger.LogInformation(
                        "Back-channel logout is switched off: notices are skipped, from the one for session {SessionId} of application {ApplicationId} before attempt {Attempt}; the summary counts them",
                        target.SessionId, target.ApplicationId, attempt);
                }

                return;
            }

            if (await _resolver.CurrentAsync(target, stoppingToken) is not { } current)
            {
                _counters.Skipped(target.ApplicationId);
                if (_counters.FirstThisInterval(BackchannelLogoutCounters.Kinds.NoLongerRegistered, target.ApplicationId))
                {
                    _logger.LogInformation(
                        "Back-channel logout: application {ApplicationId} was switched off, deleted or cleared its address; its notices stop, from the one for session {SessionId} before attempt {Attempt}; the summary counts them",
                        target.ApplicationId, target.SessionId, attempt);
                }

                return;
            }

            target = current;

            var (outcome, status) = await AttemptAsync(target, stoppingToken);
            LogAttempt(target, outcome, status, attempt);

            TimeSpan? retryAfter = outcome switch
            {
                BackchannelLogoutOutcome.Unavailable when unavailableRetries < _options.RetryDelays.Count =>
                    _options.RetryDelays[unavailableRetries],
                BackchannelLogoutOutcome.Forbidden when !forbiddenRetried =>
                    _options.ForbiddenRetryDelay,
                _ => null,
            };

            if (retryAfter is { } delay)
            {
                if (outcome == BackchannelLogoutOutcome.Forbidden)
                {
                    forbiddenRetried = true;
                }
                else
                {
                    unavailableRetries++;
                }
                await Task.Delay(delay, _timeProvider, stoppingToken);
                continue;
            }

            Count(target.ApplicationId, outcome);
            return;
        }
    }

    private async Task<(BackchannelLogoutOutcome Outcome, int? Status)> AttemptAsync(
        BackchannelLogoutTarget target, CancellationToken stoppingToken)
    {
        // The slot first, then the token: a wait for a slot is not bounded by the attempt timeout,
        // and a token signed before it could reach the receiver past its two-minute exp.
        await _sendSlots.WaitAsync(stoppingToken);
        try
        {
            string token;
            try
            {
                // Signed for each attempt: a new jti, and a body a strict firewall rule judges anew.
                token = _tokens.GenerateLogoutToken(target.ApplicationCode, target.UserId, target.SessionId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Back-channel logout: the token for session {SessionId} of application {ApplicationId} could not be signed",
                    target.SessionId, target.ApplicationId);
                return (BackchannelLogoutOutcome.SigningFailed, null);
            }

            using var timeout = new CancellationTokenSource(_options.AttemptTimeout, _timeProvider);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timeout.Token);
            using var request = new HttpRequestMessage(HttpMethod.Post, target.Address)
            {
                Content = new FormUrlEncodedContent([new KeyValuePair<string, string>(BackchannelLogoutTokens.FormField, token)]),
            };

            try
            {
                var client = _httpClientFactory.CreateClient(HttpClientName);
                // The headers are enough: the body is never read (§2.8 gives it no meaning).
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token);
                return (Classify(response.StatusCode), (int)response.StatusCode);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
            {
                return (BackchannelLogoutOutcome.Unavailable, null);
            }
            catch (HttpRequestException ex) when (IsAddressRefusal(ex))
            {
                return (BackchannelLogoutOutcome.AddressRefused, null);
            }
            catch (HttpRequestException)
            {
                return (BackchannelLogoutOutcome.Unavailable, null);
            }
        }
        finally
        {
            _sendSlots.Release();
        }
    }

    private static BackchannelLogoutOutcome Classify(HttpStatusCode status) => (int)status switch
    {
        >= 200 and < 300 => BackchannelLogoutOutcome.Delivered,
        >= 300 and < 400 => BackchannelLogoutOutcome.Redirected,
        403 => BackchannelLogoutOutcome.Forbidden,
        429 => BackchannelLogoutOutcome.Unavailable,
        >= 400 and < 500 => BackchannelLogoutOutcome.Refused,
        _ => BackchannelLogoutOutcome.Unavailable,
    };

    private static bool IsAddressRefusal(Exception ex)
    {
        for (var inner = ex.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (inner is OutboundAddressRefusedException)
            {
                return true;
            }
        }

        return false;
    }

    private void Count(Guid applicationId, BackchannelLogoutOutcome outcome)
    {
        switch (outcome)
        {
            case BackchannelLogoutOutcome.Delivered:
                _counters.Delivered(applicationId);
                break;
            case BackchannelLogoutOutcome.Refused or BackchannelLogoutOutcome.Forbidden:
                _counters.Refused(applicationId);
                break;
            case BackchannelLogoutOutcome.SigningFailed:
                _counters.Dropped(applicationId);
                break;
            default:
                _counters.Failed(applicationId);
                break;
        }
    }

    private void LogAttempt(BackchannelLogoutTarget target, BackchannelLogoutOutcome outcome, int? status, int attempt)
    {
        // The record of delivery (D-B2-2 (a)): one line per attempt, Information when it was
        // taken, Warning otherwise. 200 and 204 are what §2.8 names; another 2xx is taken, and said.
        var level = outcome == BackchannelLogoutOutcome.Delivered ? LogLevel.Information : LogLevel.Warning;
        var hint = outcome switch
        {
            BackchannelLogoutOutcome.Forbidden => "; a 403 may come from a web application firewall in front of the receiver",
            BackchannelLogoutOutcome.Delivered when status is not (200 or 204) => "; the specification names 200 or 204",
            _ => string.Empty,
        };

        _logger.Log(level,
            "Back-channel logout to application {ApplicationId} for session {SessionId}: {Outcome} (status {Status}, attempt {Attempt}){Hint}",
            target.ApplicationId, target.SessionId, outcome, status, attempt, hint);
    }

    public void Dispose() => _sendSlots.Dispose();
}
