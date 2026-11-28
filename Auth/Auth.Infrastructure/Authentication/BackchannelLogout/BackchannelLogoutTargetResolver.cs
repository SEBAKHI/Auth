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
/// that ended the session already knew (A-D3); the session row is read only when the person or
/// the application is missing, and a missing row with both known is still delivered (the row is
/// written on a path allowed to fail). The application's registration is reused for
/// <see cref="BackchannelLogoutOptions.RegistrationCacheLifetime"/> (A-D7), so a mass event reads
/// it once every few seconds, not once per session.
/// </summary>
/// <remarks>
/// Nothing is delivered for a platform app's own session (no application), a deleted or switched
/// off application, or one with no address. A session whose row is gone and whose person was not
/// known is not delivered either: the logout token names its person, and nothing else does.
/// </remarks>
public sealed class BackchannelLogoutTargetResolver
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly BackchannelLogoutOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<BackchannelLogoutTargetResolver> _logger;
    private readonly ConcurrentDictionary<Guid, (BackchannelLogoutRegistration? Registration, DateTimeOffset ReadAt)> _registrations = new();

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

            if (userId is null)
            {
                _logger.LogWarning(
                    "Back-channel logout: session {SessionId} of application {ApplicationId} has no row and its person is not known; it is not notified",
                    notice.SessionId, applicationId);
                return null;
            }
        }

        var registration = await RegistrationAsync(applicationId.Value, cancellationToken);
        if (registration is not { IsActive: true, BackchannelLogoutUri: { Length: > 0 } address } ||
            !Uri.TryCreate(address, UriKind.Absolute, out var uri))
        {
            return null;
        }

        return new BackchannelLogoutTarget(notice.SessionId, userId.Value, applicationId.Value, registration.Code, uri);
    }

    private async Task<BackchannelLogoutRegistration?> RegistrationAsync(Guid applicationId, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        if (_registrations.TryGetValue(applicationId, out var cached) && now - cached.ReadAt < _options.RegistrationCacheLifetime)
        {
            return cached.Registration;
        }

        await using var scope = _scopeFactory.CreateAsyncScope();
        var registration = await scope.ServiceProvider.GetRequiredService<IApplicationRepository>()
            .GetBackchannelLogoutRegistrationAsync(applicationId, cancellationToken);
        _registrations[applicationId] = (registration, now);
        return registration;
    }
}
