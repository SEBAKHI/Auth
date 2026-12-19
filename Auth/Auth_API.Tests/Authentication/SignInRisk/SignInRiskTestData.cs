using System.Net;
using Auth.Application.Features.Authentication.SignInRisk;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.ReadModels.Authentication;

namespace Auth_API.Tests.Authentication.SignInRisk;

/// <summary>The sign-ins, histories and IP data the S25 tests compare. Documentation addresses only.</summary>
internal static class SignInRiskTestData
{
    public static readonly DateTime SignInAt = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>An address in Germany, network 64500.</summary>
    public const string Berlin = "198.51.100.7";

    /// <summary>Another address in Germany, on network 64500 too.</summary>
    public const string BerlinOther = "198.51.100.8";

    /// <summary>An address in Germany on another network, 64501.</summary>
    public const string BerlinMobile = "192.0.2.77";

    /// <summary>An address in France, network 64502.</summary>
    public const string Paris = "203.0.113.5";

    /// <summary>A public address the data does not hold.</summary>
    public const string Nowhere = "192.0.2.44";

    public static IIpIntelligence Data() => new MapIntelligence(new Dictionary<string, IpFacts>
    {
        [Berlin] = new("DE", 64500, "Germany", "Example Net DE"),
        [BerlinOther] = new("DE", 64500, "Germany", "Example Net DE"),
        [BerlinMobile] = new("DE", 64501, "Germany", "Example Mobile DE"),
        [Paris] = new("FR", 64502, "France", "Example Net FR"),
    });

    public static SignInSucceededEvent SignIn(
        string? address = Berlin,
        ClientAddressProvenance provenance = ClientAddressProvenance.Gateway,
        DeviceNovelty novelty = DeviceNovelty.Known,
        Guid? currentAttemptId = null,
        bool priorKnown = true,
        DateTime? prior = null,
        DateTime? createdAt = null,
        bool noAttemptRow = false,
        bool alertEligible = false,
        string? deviceName = "Chrome on Windows")
    {
        var userId = Guid.NewGuid();
        return new(
            EventId: Guid.NewGuid(),
            UserId: userId,
            Email: "owner@example.com",
            DisplayName: "Jane Doe",
            Novelty: novelty,
            AlertEligible: alertEligible,
            DeviceName: deviceName,
            IpAddress: address,
            Provenance: provenance,
            SignInAt: SignInAt,
            SessionId: Guid.NewGuid(),
            CurrentAttemptId: noAttemptRow ? null : currentAttemptId ?? Guid.NewGuid(),
            PriorSignInKnown: priorKnown,
            PriorLastLoginUtc: priorKnown ? prior ?? SignInAt.AddDays(-2) : null,
            AccountCreatedAt: createdAt ?? SignInAt.AddYears(-1),
            TriggeredBy: userId,
            OccurredAt: new DateTimeOffset(SignInAt));
    }

    public static SignInAttemptEvidence History(params string[] addresses) =>
        new(addresses.Length, Flooded: false, FailuresAfterFloor: 0, addresses);

    public static SignInAttemptEvidence History(int failures, params string[] addresses) =>
        new(addresses.Length + failures, Flooded: false, failures, addresses);

    public static SignInAttemptEvidence Flood() => new(100_001, Flooded: true, 0, []);

    public static SignInRiskInput Input(
        SignInSucceededEvent signIn,
        SignInAttemptEvidence? attempts,
        bool activityKnown = true,
        DateTime? otherActivity = null,
        int dormancyDays = 90) => new(signIn, activityKnown, otherActivity, attempts, dormancyDays);

    public static SignInRiskEvaluator Evaluator(IIpIntelligence? data = null) => new(
        [new NewDeviceRiskRule(), new NewCountryRiskRule(), new NewNetworkRiskRule(), new AfterFailuresRiskRule(), new DormantRiskRule()],
        data ?? Data());

    private sealed class MapIntelligence(Dictionary<string, IpFacts> map) : IIpIntelligence
    {
        public IpFacts Lookup(IPAddress address) => map.GetValueOrDefault(address.ToString());
    }
}

/// <summary>
/// The platform sign-in's notice is decided by the risk handler since S25 PR C (AD7): the
/// builder hands the sign-in over and the handler publishes the new-device notice. A suite
/// that counts the notices its publisher sees routes the hand-over through the real
/// handler with this, so it still counts the platform sign-in's notice, through the same
/// publisher, exactly where it is sent.
/// </summary>
internal static class SignInRiskHandOver
{
    /// <summary>
    /// The real handler over an account with no history (no other session, no attempt row
    /// but this one), the IP data of <see cref="SignInRiskTestData.Data"/>, and an empty
    /// delivery log unless one is given; <c>Monitor</c> unless settings are given; the
    /// system clock unless one is given.
    /// </summary>
    public static Auth_API.Modules.Authentication.EventHandlers.SignInRiskEventHandler Handler(
        MediatR.IPublisher publisher,
        Auth.Application.Configuration.RiskSettings? risk = null,
        Auth.Domain.Interfaces.Repositories.ISignInRiskReadRepository? reads = null,
        Auth.Domain.Interfaces.Repositories.INotificationOutboxRepository? outbox = null,
        IIpIntelligence? data = null,
        Auth_API.Tests.Helpers.CapturingLogger<Auth_API.Modules.Authentication.EventHandlers.SignInRiskEventHandler>? log = null,
        TimeProvider? clock = null) =>
        new(
            reads ?? new EmptyHistory(),
            SignInRiskTestData.Evaluator(data),
            Auth_API.Tests.Helpers.TestHelpers.CreateOptions(risk ?? new Auth.Application.Configuration.RiskSettings()),
            Auth_API.Tests.Helpers.TestHelpers.CreateOptions(new Auth.Application.Configuration.AccountDeletionSettings()),
            outbox ?? new Mock<Auth.Domain.Interfaces.Repositories.INotificationOutboxRepository>().Object,
            data ?? SignInRiskTestData.Data(),
            publisher,
            clock ?? TimeProvider.System,
            log ?? new Auth_API.Tests.Helpers.CapturingLogger<Auth_API.Modules.Authentication.EventHandlers.SignInRiskEventHandler>());

    /// <summary>Sends every hand-over the mock receives to a real handler that publishes through the same mock.</summary>
    public static void Route(
        Mock<MediatR.IPublisher> publisher,
        Auth.Application.Configuration.RiskSettings? risk = null,
        Auth_API.Tests.Helpers.CapturingLogger<Auth_API.Modules.Authentication.EventHandlers.SignInRiskEventHandler>? log = null,
        Action<SignInSucceededEvent, CancellationToken>? observe = null)
    {
        var handler = Handler(publisher.Object, risk, log: log);
        publisher
            .Setup(p => p.Publish(It.IsAny<SignInSucceededEvent>(), It.IsAny<CancellationToken>()))
            .Returns<SignInSucceededEvent, CancellationToken>((signIn, token) =>
            {
                observe?.Invoke(signIn, token);
                return handler.Handle(signIn, token);
            });
    }

    /// <summary>An account whose only row is this sign-in's: nothing to compare with.</summary>
    private sealed class EmptyHistory : Auth.Domain.Interfaces.Repositories.ISignInRiskReadRepository
    {
        public Task<DateTime?> GetLatestOtherSessionActivityAsync(Guid userId, Guid excludedSessionId, CancellationToken cancellationToken) =>
            Task.FromResult<DateTime?>(null);

        public Task<SignInAttemptEvidence> GetAttemptEvidenceAsync(SignInAttemptQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(SignInRiskTestData.History());
    }
}

/// <summary>A sign-in builder with every collaborator stubbed to succeed, for the tests of what it publishes.</summary>
internal static class SignInRiskBuilder
{
    public static Auth.Application.Features.Authentication.Common.LoginResponseBuilder Builder(
        MediatR.IPublisher publisher,
        IRequestClientAddress clientAddress,
        Auth.Domain.ValueObjects.PriorSignIn prior,
        Auth.Domain.Interfaces.Repositories.ILoginAttemptRepository? attempts = null,
        Auth.Domain.Interfaces.Repositories.IUserKnownDeviceRepository? devices = null)
    {
        var claims = new Mock<ITokenClaimsResolver>();
        claims.Setup(r => r.ResolveAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TokenClaims([], [], []));
        var jwt = new Mock<IJwtTokenService>();
        jwt.Setup(s => s.GenerateAccessToken(
                It.IsAny<Auth.Domain.Entities.User>(), It.IsAny<IEnumerable<string>>(), It.IsAny<IEnumerable<string>>(),
                It.IsAny<Auth.Application.Interfaces.AccessTokenAuthentication>(), It.IsAny<Guid>(),
                It.IsAny<IEnumerable<(Guid OrganizationId, string Code)>?>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<TokenOrganization?>()))
            .Returns("access-token");
        jwt.Setup(s => s.GenerateRefreshToken()).Returns("refresh-token");
        var keys = new Auth_API.Tests.Helpers.FakeCredentialHasher();
        keys.MapAll(_ => "hash");
        var lockout = new Mock<Auth.Application.Interfaces.IAccountLockout>();
        lockout.Setup(l => l.RecordSignInAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(prior);
        if (devices is null)
        {
            var ledger = new Mock<Auth.Domain.Interfaces.Repositories.IUserKnownDeviceRepository>();
            ledger.Setup(r => r.UpsertAsync(It.IsAny<Auth.Domain.Entities.UserKnownDevice>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
            devices = ledger.Object;
        }

        return new Auth.Application.Features.Authentication.Common.LoginResponseBuilder(
            claims.Object, Auth_API.Tests.Helpers.TestHelpers.CreatePlatformMfaPolicy(), jwt.Object, keys,
            new Mock<Auth.Domain.Interfaces.Repositories.IRefreshTokenRepository>().Object, lockout.Object,
            attempts ?? new Mock<Auth.Domain.Interfaces.Repositories.ILoginAttemptRepository>().Object,
            new Mock<Auth.Domain.Interfaces.Repositories.IUserSessionRepository>().Object,
            new Mock<Auth.Domain.Interfaces.Repositories.IIdpSessionRepository>().Object, devices,
            new Mock<IGeoIpLookup>().Object, new Mock<ICredentialRevocationService>().Object, publisher,
            Auth_API.Tests.Helpers.TestHelpers.CreateOptions(new Auth.Application.Configuration.JwtSettings { Issuer = "test", AccessTokenLifetimeMinutes = 15, RefreshTokenLifetimeDays = 7 }),
            Auth_API.Tests.Helpers.TestHelpers.CreateOptions(new Auth.Application.Configuration.IdentityProviderSettings()),
            Auth_API.Tests.Helpers.TestHelpers.CreateOptions(new Auth.Application.Configuration.NotificationSettings()),
            Auth_API.Tests.Helpers.TestHelpers.CreateOptions(new Auth.Application.Configuration.SessionSettings()),
            TimeProvider.System, Auth_API.Tests.Helpers.TestHelpers.BrowserSignIn(), clientAddress,
            new Auth_API.Tests.Helpers.CapturingLogger<Auth.Application.Features.Authentication.Common.LoginResponseBuilder>());
    }
}
