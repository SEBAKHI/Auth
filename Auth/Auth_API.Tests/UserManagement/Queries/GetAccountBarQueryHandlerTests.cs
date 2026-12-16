using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Users.GetAccountBar;
using Auth.Application.Features.Users.GetMyApplications;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Access;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.UserManagement.Queries;

/// <summary>
/// The account bar of a linked application (owner decisions of 2026-11-02): the person the
/// single sign-on cookie names, and their tiles by the rule IAM's Home uses.
/// </summary>
public class GetAccountBarQueryHandlerTests
{
    private const string Cookie = "sso-cookie";

    private readonly Mock<IIdpSessionReader> _sessions = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IApplicationAccessRepository> _accessRepository = new();
    private readonly Mock<IImageUrlComposer> _images = new();
    private readonly Mock<IJwtTokenService> _tokens = new();
    private readonly Mock<ILogger<GetAccountBarQueryHandler>> _logger = new();

    public GetAccountBarQueryHandlerTests()
    {
        _images
            .Setup(c => c.Compose(It.IsAny<string?>()))
            .Returns((string? key) => key is null ? null : $"https://cdn.example.com/{key}");
    }

    private GetAccountBarQueryHandler Handler(params string[] firstPartyOrigins) => new(
        _sessions.Object,
        _users.Object,
        new MyApplicationsList(
            _accessRepository.Object,
            new ApplicationLaunchTarget(TestHelpers.CreateOptions(new JwtSettings { Issuer = "https://id.example.com" })),
            _images.Object,
            TestHelpers.CreateOptions(new IdentityProviderSettings { FirstPartySpaOrigins = firstPartyOrigins })),
        _images.Object,
        _tokens.Object,
        _logger.Object);

    private static User CreateUser(UserStatus status = UserStatus.Active) => new(
        id: Guid.NewGuid(),
        email: "maya@example.com",
        normalizedEmail: "MAYA@EXAMPLE.COM",
        passwordHash: "hash",
        firstName: "Maya",
        lastName: "Haddad",
        displayName: null,
        phoneNumber: null,
        status: status,
        emailConfirmed: true,
        phoneConfirmed: false,
        twoFactorEnabled: false,
        failedLoginAttempts: 0,
        lockoutEnd: null,
        lastLoginAt: null,
        passwordChangedAt: DateTime.UtcNow,
        mustChangePassword: false,
        preferredLanguage: "ar",
        timeZone: null,
        metadata: null,
        isSystemUser: false,
        createdAt: DateTime.UtcNow,
        createdBy: Guid.Empty,
        modifiedAt: null,
        modifiedBy: null,
        profileImageUrl: "avatars/maya.webp");

    private void SessionFor(User user) =>
        _sessions
            .Setup(r => r.FindLiveAsync(Cookie, IdpSessionReadMode.Inspect, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IdpSession(
                Guid.NewGuid(), user.Id, "hash", DateTime.UtcNow, DateTime.UtcNow.AddHours(1),
                revokedAt: null, ipAddress: null, deviceInfo: null));

    private static UserApplicationAccess Access(string name, string? baseUrl) =>
        new(Guid.NewGuid(), name.ToUpperInvariant(), name, "logos/app.webp", IsActive: true,
            ViaOpenAccess: true, ViaGrant: false, LogoUrlDark: null, baseUrl, InitiateLoginUri: null,
            HasBrowserSignIn: true);

    [Fact]
    public async Task NoLiveSession_AsksToSignIn_AndReadsNothingElse()
    {
        var result = await Handler().Handle(new GetAccountBarQuery(Cookie), CancellationToken.None);

        result.Value.Should().Be(AccountBarResult.SignIn);
        _users.VerifyNoOtherCalls();
        _accessRepository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TheSessionIsOnlyInspected_SoDrawingTheBarNeverKeepsAnIdleSessionAlive()
    {
        await Handler().Handle(new GetAccountBarQuery(Cookie), CancellationToken.None);

        _sessions.Verify(
            r => r.FindLiveAsync(Cookie, IdpSessionReadMode.Inspect, It.IsAny<CancellationToken>()), Times.Once);
        _sessions.Verify(
            r => r.FindLiveAsync(It.IsAny<string?>(), It.Is<IdpSessionReadMode>(m => m != IdpSessionReadMode.Inspect),
                It.IsAny<CancellationToken>()),
            Times.Never);
        _sessions.Verify(r => r.RecordUseAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(UserStatus.Inactive)]
    [InlineData(UserStatus.Pending)]
    public async Task AnAccountThatMayNoLongerSignIn_IsNotShownAsSignedIn(UserStatus status)
    {
        var user = CreateUser(status);
        SessionFor(user);
        _users.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);

        var result = await Handler().Handle(new GetAccountBarQuery(Cookie), CancellationToken.None);

        result.Value.Should().Be(AccountBarResult.SignIn);
        _accessRepository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ASignedInPerson_GetsTheirIdentity_AndTheTilesHomeShows()
    {
        var user = CreateUser();
        SessionFor(user);
        _users.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _accessRepository
            .Setup(r => r.GetApplicationsForUserAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                Access("Crm", "https://crm.example.com/"),
                // One of the platform's own apps registered as an application: Home leaves it out.
                Access("Console", "https://console.example.com/"),
                // No safe way in: Home leaves it out too.
                Access("Legacy", "http://legacy.example.com/")
            ]);

        var result = await Handler("https://console.example.com").Handle(
            new GetAccountBarQuery(Cookie), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.SignInRequired.Should().BeFalse();
        var account = result.Value.Account!;
        account.Name.Should().Be("Maya Haddad");
        account.Email.Should().Be("maya@example.com");
        account.ProfileImageUrl.Should().Be("https://cdn.example.com/avatars/maya.webp");
        account.PreferredLanguage.Should().Be("ar");
        account.Applications.Select(a => a.Name).Should().Equal("Crm");
        account.Applications[0].LaunchUrl.Should().Be("https://crm.example.com/");
    }

    // OI-326 PR D: the bar gives a live session's browser its rate-limit identity back when the
    // one it presented names no one (missing, unverifiable or expired: the API passes null); the
    // API writes it beside the bar. One that names someone else is expired, and nothing is signed
    // in its place (review of #231, R2-3).

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALiveSession_GivesBackItsIdentity_WhenThePresentedOneNamesNoOne(bool persistent)
    {
        var user = CreateUser();
        var session = LiveSessionOf(user, persistent);
        _tokens.Setup(t => t.GenerateRateLimitIdentity(user.Id, session.ExpiresAt)).Returns("the-identity");

        var result = await Handler().Handle(new GetAccountBarQuery(Cookie, RateLimitIdentityPerson: null), CancellationToken.None);

        result.Value.SignInRequired.Should().BeFalse();
        result.Value.RateLimitIdentity.Should().Be(new RateLimitIdentityGrant("the-identity", persistent ? session.ExpiresAt : null),
            "the session's person, its cookie lasting as long as the session's");
        result.Value.ExpiresRateLimitIdentity.Should().BeFalse();
    }

    /// <summary>
    /// Review of #231 (R2-3): an identity that verified but names someone other than the session's person is
    /// expired, and nothing is signed in its place: re-signing it on each read would let one holder of many
    /// accounts force a signature per read. Every legitimate change of person is a sign-in, which writes the
    /// new identity.
    /// </summary>
    [Theory]
    [InlineData("6f9619ff-8b86-d011-b42d-00c04fc964ff")]
    [InlineData("not-a-person")]
    public async Task ALiveSession_ExpiresAnIdentityNamingSomeoneElse_AndSignsNone(string presented)
    {
        var user = CreateUser();
        LiveSessionOf(user, persistent: false);

        var result = await Handler().Handle(new GetAccountBarQuery(Cookie, presented), CancellationToken.None);

        result.Value.SignInRequired.Should().BeFalse("the bar is still drawn for the session's person");
        result.Value.Account.Should().NotBeNull();
        result.Value.ExpiresRateLimitIdentity.Should().BeTrue();
        result.Value.RateLimitIdentity.Should().BeNull();
        _tokens.Verify(t => t.GenerateRateLimitIdentity(It.IsAny<Guid>(), It.IsAny<DateTime>()), Times.Never());
    }

    /// <summary>
    /// Review of #231 (R2-6): a failure to sign the identity fails no read. The bar is drawn without an identity,
    /// and a warning says why.
    /// </summary>
    [Fact]
    public async Task ASigningFailure_FailsNoRead_TheBarIsDrawnWithoutAnIdentity()
    {
        var user = CreateUser();
        LiveSessionOf(user, persistent: false);
        _tokens
            .Setup(t => t.GenerateRateLimitIdentity(It.IsAny<Guid>(), It.IsAny<DateTime>()))
            .Throws(new System.Security.Cryptography.CryptographicException("the key is unavailable"));

        var result = await Handler().Handle(new GetAccountBarQuery(Cookie, RateLimitIdentityPerson: null), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.Account.Should().NotBeNull();
        result.Value.RateLimitIdentity.Should().BeNull();
        _logger.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.Is<System.Security.Cryptography.CryptographicException>(exception => exception != null),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once());
    }

    [Fact]
    public async Task ALiveSession_GivesNoIdentity_WhenThePresentedOneNamesItsPerson()
    {
        var user = CreateUser();
        LiveSessionOf(user, persistent: false);

        var result = await Handler().Handle(new GetAccountBarQuery(Cookie, user.Id.ToString()), CancellationToken.None);

        result.Value.SignInRequired.Should().BeFalse();
        result.Value.RateLimitIdentity.Should().BeNull("the browser already holds it: signing one on every page view would be waste");
        result.Value.ExpiresRateLimitIdentity.Should().BeFalse();
        _tokens.Verify(t => t.GenerateRateLimitIdentity(It.IsAny<Guid>(), It.IsAny<DateTime>()), Times.Never());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoIdentity_WithoutALiveSession_OrForAnAccountThatMayNoLongerSignIn(bool locked)
    {
        if (locked)
        {
            var user = CreateUser(UserStatus.Inactive);
            LiveSessionOf(user, persistent: false);
        }

        var result = await Handler().Handle(new GetAccountBarQuery(Cookie, RateLimitIdentityPerson: null), CancellationToken.None);

        result.Value.SignInRequired.Should().BeTrue();
        result.Value.RateLimitIdentity.Should().BeNull();
        _tokens.Verify(t => t.GenerateRateLimitIdentity(It.IsAny<Guid>(), It.IsAny<DateTime>()), Times.Never());
    }

    /// <summary>A live session of <paramref name="user"/>, who may sign in and has no tiles.</summary>
    private IdpSession LiveSessionOf(User user, bool persistent)
    {
        var session = IdpSession.Create(Guid.NewGuid(), user.Id, "hash", persistent, TimeSpan.FromHours(10), DateTime.UtcNow, null, null);
        _sessions
            .Setup(r => r.FindLiveAsync(Cookie, IdpSessionReadMode.Inspect, It.IsAny<CancellationToken>()))
            .ReturnsAsync(session);
        _users.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _accessRepository
            .Setup(r => r.GetApplicationsForUserAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        return session;
    }
}
