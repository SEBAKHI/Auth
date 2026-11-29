using System.Collections.Concurrent;
using Auth.Application.Interfaces;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Auth.Infrastructure.Authentication.BackchannelLogout;

/// <summary>One logout token to deliver: the ended session, its person, and where its application listens.</summary>
/// <param name="SessionId">The ended session, the token's <c>sid</c>.</param>
/// <param name="UserId">Its person, the token's <c>sub</c>.</param>
/// <param name="ApplicationId">Its application.</param>
/// <param name="ApplicationCode">The application's code, the token's <c>aud</c>.</param>
/// <param name="Address">The application's registered back-channel logout address.</param>
public sealed record BackchannelLogoutTarget(
    Guid SessionId,
    Guid UserId,
    Guid ApplicationId,
    string ApplicationCode,
    Uri Address);

/// <summary>
/// Turns a notice into a delivery, or into nothing (OI-155 PR B2). A notice carries what the path
/// that ended the session already knew (A-D3). When it names the application, the application's
/// registration is read first, and the session row only if the application can be told and the
/// person is missing (review F4): an application-wide end of an application with no address reads
/// no row. A missing row with both known is still delivered (the row is written on a path allowed
/// to fail). The registration is reused for
/// <see cref="BackchannelLogoutOptions.RegistrationCacheLifetime"/> (A-D7), so a mass event reads
/// it once every few seconds, not once per session.
/// </summary>
/// <remarks>
/// Nothing is delivered for a platform app's own session (no application), a deleted or switched
/// off application, one with no address, or one whose address is not <c>https</c> (<c>http</c>
/// only on a loopback host, in Development: review F2, checked here whatever wrote the row). A
/// session whose row is gone and whose person was not known is not delivered either: the logout
/// token names its person, and nothing else does.
/// </remarks>
public sealed class BackchannelLogoutTargetResolver
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly BackchannelLogoutOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<BackchannelLogoutTargetResolver> _logger;
    private readonly ConcurrentDictionary<Guid, (Registered? Registered, DateTimeOffset ReadAt)> _registrations = new();

    public BackchannelLogoutTargetResolver(
        IServiceScopeFactory scopeFactory,
        BackchannelLogoutOptions options,
        TimeProvider timeProvider,
        ILogger<BackchannelLogoutTargetResolver> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>The delivery the notice asks for, or null when there is nothing to deliver.</summary>
    public async Task<BackchannelLogoutTarget?> ResolveAsync(BackchannelLogoutNotice notice, CancellationToken cancellationToken)
    {
        var userId = notice.UserId;
        var applicationId = notice.ApplicationId;
        Registered? registered = null;

        if (applicationId is { } known && userId is not null)
        {
            // The registration first: most applications register nothing, and then no row is read.
            registered = await RegisteredAsync(known, cancellationToken);
            if (registered is null)
            {
                return null;
            }
        }

        if (userId is null || applicationId is null)
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var session = await scope.ServiceProvider.GetRequiredService<IUserSessionRepository>()
                .GetByIdAsync(notice.SessionId, cancellationToken);

            if (session is not null)
            {
                userId ??= session.UserId;
                applicationId ??= session.ApplicationId;
            }

            if (applicationId is null)
            {
                // A platform app's own session, or a session whose row is gone and whose path did
                // not know its application: no application to tell.
                return null;
            }

            registered ??= await RegisteredAsync(applicationId.Value, cancellationToken);
            if (registered is null)
            {
                return null;
            }

            if (userId is null)
            {
                _logger.LogWarning(
                    "Back-channel logout: session {SessionId} of application {ApplicationId} has no row and its person is not known; it is not notified",
                    notice.SessionId, applicationId);
                return null;
            }
        }

        if (registered is not { } found)
        {
            return null;
        }

        return new BackchannelLogoutTarget(notice.SessionId, userId.Value, applicationId.Value, found.Code, found.Address);
    }

    /// <summary>
    /// <paramref name="target"/> as its application's registration says now (review F1): its
    /// current code and address, or null when the application was switched off, deleted or
    /// cleared its address since. Read through the same cache, before every attempt.
    /// </summary>
    public async Task<BackchannelLogoutTarget?> CurrentAsync(BackchannelLogoutTarget target, CancellationToken cancellationToken)
    {
        var registered = await RegisteredAsync(target.ApplicationId, cancellationToken);
        return registered is { } now
            ? target with { ApplicationCode = now.Code, Address = now.Address }
            : null;
    }

    /// <summary>The application's code and the address it may be told at, or null when it may not be told.</summary>
    private async Task<Registered?> RegisteredAsync(Guid applicationId, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        if (_registrations.TryGetValue(applicationId, out var cached) && now - cached.ReadAt < _options.RegistrationCacheLifetime)
        {
            return cached.Registered;
        }

        await using var scope = _scopeFactory.CreateAsyncScope();
        var registration = await scope.ServiceProvider.GetRequiredService<IApplicationRepository>()
            .GetBackchannelLogoutRegistrationAsync(applicationId, cancellationToken);

        // Judged once per read, so a refused address is written once per cache lifetime, not
        // once per notice.
        var registered = Judge(registration);
        _registrations[applicationId] = (registered, now);
        return registered;
    }

    private Registered? Judge(BackchannelLogoutRegistration? registration)
    {
        if (registration is not { BackchannelLogoutUri: { Length: > 0 } address } ||
            !Uri.TryCreate(address, UriKind.Absolute, out var uri))
        {
            return null;
        }

        // The validators allow only these; a row written any other way (a script, a restore, a
        // later writer) is refused here, so a token is never posted in clear.
        var allowed = uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp ||
                      (uri.Scheme == Uri.UriSchemeHttp && _options.AllowLoopback && uri.IsLoopback);
        if (!allowed)
        {
            _logger.LogWarning(
                "Back-channel logout: application {ApplicationId} registered an address that is not https; it is not notified",
                registration.ApplicationId);
            return null;
        }

        return new Registered(registration.Code, uri);
    }

    private readonly record struct Registered(string Code, Uri Address);
}
