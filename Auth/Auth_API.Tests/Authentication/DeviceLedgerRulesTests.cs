using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth_API.Tests.Helpers;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// OI-305 through the real <see cref="LoginResponseBuilder"/> over a ledger that keeps rows the
/// way the database does (<see cref="InMemoryKnownDevices"/>): what a row on either side of the
/// adoption cutoff becomes (rule 3, T5), and what an identifier-less platform sign-in does to the
/// row it matches (rule 2).
/// </summary>
/// <remarks>
/// The owner's decision D-199-1 (2026-12-06): the device is known by the identifier this server
/// placed in the browser, never by browser family and system alone. Deliberate break: drop the
/// <c>FirstSeenAt</c> condition from the fake's adoption probe (and the repository's); the
/// post-cutoff case goes red.
/// </remarks>
public class DeviceLedgerRulesTests
{
    private const string ChromeOnWindows =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120.0 Safari/537.36";

    private const string Address = "203.0.113.10";
    private const string BrowserId = "device-abc";

    private static readonly string Identifierless = UserKnownDevice.ComputeHash(null, "Chrome", "Windows");
    private static readonly string Identified = UserKnownDevice.ComputeHash(BrowserId, "Chrome", "Windows");

    private readonly InMemoryKnownDevices _devices = new();
    private readonly List<NewDeviceSignInEvent> _alerts = [];
    private readonly User _user = TestHelpers.CreateUser(email: "user@example.com");

    private LoginResponseBuilder Builder()
    {
        var claims = new Mock<ITokenClaimsResolver>();
        claims.Setup(r => r.ResolveAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TokenClaims([], [], []));

        var jwt = new Mock<IJwtTokenService>();
        jwt.Setup(s => s.GenerateAccessToken(
                It.IsAny<User>(), It.IsAny<IEnumerable<string>>(), It.IsAny<IEnumerable<string>>(),
                It.IsAny<AccessTokenAuthentication>(),
                It.IsAny<Guid>(), It.IsAny<IEnumerable<(Guid OrganizationId, string Code)>?>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<TokenOrganization?>()))
            .Returns("access-token");
        jwt.Setup(s => s.GenerateRefreshToken()).Returns("refresh-token");
        jwt.Setup(s => s.GetTokenId(It.IsAny<string>())).Returns(Guid.NewGuid().ToString());

        var keys = new FakeCredentialHasher();
        keys.MapAll(_ => "hash");

        // An account that has signed in before.
        var lockout = new Mock<IAccountLockout>();
        lockout
            .Setup(l => l.RecordSignInAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(PriorSignIn.At(DateTime.UtcNow.AddDays(-3)));

        var publisher = new Mock<IPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<NewDeviceSignInEvent>(), It.IsAny<CancellationToken>()))
            .Callback((NewDeviceSignInEvent alert, CancellationToken _) => _alerts.Add(alert))
            .Returns(Task.CompletedTask);
        // A platform sign-in's notice is decided by the risk handler (S25 PR C, AD7).
        SignInRisk.SignInRiskHandOver.Route(publisher);

        return new LoginResponseBuilder(
            claims.Object,
            TestHelpers.CreatePlatformMfaPolicy(),
            jwt.Object,
            keys,
            new Mock<IRefreshTokenRepository>().Object,
            lockout.Object,
            new Mock<ILoginAttemptRepository>().Object,
            new Mock<IUserSessionRepository>().Object,
            new Mock<IIdpSessionRepository>().Object,
            _devices,
            new Mock<IGeoIpLookup>().Object,
            new Mock<ICredentialRevocationService>().Object,
            publisher.Object,
            TestHelpers.CreateOptions(new JwtSettings { Issuer = "test", AccessTokenLifetimeMinutes = 15, RefreshTokenLifetimeDays = 7 }),
            TestHelpers.CreateOptions(new IdentityProviderSettings()),
            TestHelpers.CreateOptions(new NotificationSettings { NewDeviceAlertMinIntervalMinutes = 60 }),
            TestHelpers.CreateOptions(new SessionSettings()),
            TimeProvider.System,
            TestHelpers.BrowserSignIn(),
            TestHelpers.ClientAddress(),
            NullLogger<LoginResponseBuilder>.Instance);
    }

    private async Task SignIn(string? deviceId)
    {
        var built = await Builder().BuildAsync(
            _user, Address, ChromeOnWindows, deviceId, AuthenticationMethods.Password, passwordProven: true,
            CancellationToken.None, establishIdpSession: false);
        built.IsError.Should().BeFalse();
    }

    private UserKnownDevice SeedIdentifierlessRow(DateTime firstSeenAt)
    {
        var row = new UserKnownDevice(
            Guid.NewGuid(), _user.Id, Identifierless, "Chrome on Windows", firstSeenAt, firstSeenAt.AddDays(1), null);
        _devices.Seed(row);
        return row;
    }

    // ===== rule 3: adoption only before the header shipped (T5) =====

    [Fact]
    public async Task ARowFirstSeenBeforeTheHeaderShipped_IsAdoptedByTheIdentifier_Silently()
    {
        var legacy = SeedIdentifierlessRow(UserKnownDevice.IdentifierHeaderShippedAtUtc.AddDays(-30));

        await SignIn(BrowserId);

        _alerts.Should().BeEmpty("the same browser under a better name is not a new device");
        var row = _devices.Rows.Should().ContainSingle().Subject;
        row.DeviceHash.Should().Be(Identified);
        row.Id.Should().Be(legacy.Id, "renamed, not replaced");
        row.FirstSeenAt.Should().Be(legacy.FirstSeenAt);
    }

    [Fact]
    public async Task ARowFirstSeenAfterTheHeaderShipped_IsNotAdopted_TheIdentifierIsANewDevice_AndTheRowStaysAsItWas()
    {
        // Such a row is what a sign-in that left the header out writes: with the password and a
        // common user agent, anyone can write one. A new identifier no longer inherits its silence.
        var legacy = SeedIdentifierlessRow(UserKnownDevice.IdentifierHeaderShippedAtUtc.AddDays(30));

        await SignIn(BrowserId);

        _alerts.Should().ContainSingle().Which.DeviceName.Should().Be("Chrome on Windows");
        _devices.Rows.Should().HaveCount(2);
        _devices.Rows.Single(r => r.DeviceHash == Identified).LastAlertSentAt.Should().NotBeNull();
        _devices.Rows.Single(r => r.DeviceHash == Identifierless).Should().BeEquivalentTo(legacy,
            "the identifier-less row is left exactly as it was");
    }

    // ===== rule 2: a platform sign-in without an identifier is a new device =====

    [Fact]
    public async Task IdentifierlessPlatformSignIns_AreANewDeviceEachTime_OneNoticeAnHour()
    {
        var legacy = SeedIdentifierlessRow(DateTime.UtcNow.AddDays(-10));

        await SignIn(deviceId: null);
        await SignIn(deviceId: null);

        _alerts.Should().ContainSingle("the second falls inside the per-person floor");
        var row = _devices.Rows.Should().ContainSingle().Subject;
        row.Id.Should().Be(legacy.Id);
        row.LastAlertSentAt.Should().NotBeNull("the row is stamped with the notice it sent");
        row.LastSeenAt.Should().BeAfter(legacy.LastSeenAt, "and touched");
    }
}
