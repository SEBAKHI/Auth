using System.Security.Cryptography;
using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Authorize;
using Auth.Application.Features.Authentication.DelegationConsents;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth_API.Tests.Helpers;
using ErrorOr;
using Microsoft.AspNetCore.WebUtilities;

namespace Auth_API.Tests.Authentication.DelegationConsents;

/// <summary>
/// OI-293 P5 (C1, C2, C3, D5): the consent step of authorize. Every application that acts for its
/// users elsewhere (an actor application) asks the person once per program address, the origin of
/// the request's redirect URI; after entitlement, before the organization step. The handler runs
/// over an in-memory request store, so the page's handle is the one the resume finds.
/// </summary>
public class AuthorizeDelegationConsentStepTests
{
    private const string ClientId = "MCP";
    private const string RedirectUri = "https://app.example.com/callback";
    private const string OtherProgramRedirectUri = "https://chat.example.com/cb";
    private const string Accounts = "https://accounts.example.com";
    private static readonly string Challenge = new('a', 43);

    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IApplicationAccessRepository> _access = new();
    private readonly Mock<IIdpSessionRepository> _sessions = new();
    private readonly Mock<IAuthorizationCodeRepository> _codes = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IJwtTokenService> _tokens = new();
    private readonly Mock<IOrganizationRepository> _organizations = new();
    private readonly Mock<IRoleRepository> _roles = new();
    private readonly Mock<IPermissionRepository> _permissions = new();
    private readonly Mock<IApplicationDelegationGrantRepository> _grants = new();
    private readonly Mock<IDelegationConsentRepository> _consents = new(MockBehavior.Strict);
    private readonly FakeCredentialHasher _keys = new();
    private readonly InMemoryRequests _store = new();
    private readonly List<AuthorizationCode> _issued = [];
    private readonly AdjustableTimeProvider _clock = new();
    private readonly IdentityProviderSettings _settings = new() { AccountsBaseUrl = Accounts };
    private readonly Auth.Domain.Entities.Application _application;
    private readonly Guid _userId = Guid.NewGuid();

    public AuthorizeDelegationConsentStepTests()
    {
        _keys.MapAll(value => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"hash:{value}")));
        _tokens.Setup(s => s.GenerateRefreshToken()).Returns(() => RandomNumberGenerator.GetHexString(64, lowercase: true));
        _codes
            .Setup(r => r.CreateAsync(It.IsAny<AuthorizationCode>(), It.IsAny<CancellationToken>()))
            .Callback<AuthorizationCode, CancellationToken>((code, _) => _issued.Add(code))
            .ReturnsAsync((AuthorizationCode code, CancellationToken _) => code);

        _application = TestHelpers.CreateApplication(code: ClientId);
        _application.LoadRedirectUris([RedirectUri, OtherProgramRedirectUri]);
        _application.LoadAllowedScopes("profile");
        _applications.Setup(r => r.GetByCodeAsync(ClientId, It.IsAny<CancellationToken>())).ReturnsAsync(_application);

        var session = new IdpSession(
            Guid.NewGuid(), _userId, "idp-hash", _clock.UtcNow, _clock.UtcNow.AddDays(7), null, null, null);
        _keys.Map("idp-token", "idp-hash");
        _sessions
            .Setup(r => r.GetByTokenHashAsync(FakeCredentialHasher.CandidatesOf("idp-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(session);
        _users.Setup(r => r.GetByIdAsync(_userId, It.IsAny<CancellationToken>())).ReturnsAsync(TestHelpers.CreateUser(id: _userId));
        _access.Setup(r => r.IsUserEntitledAsync(_userId, _application.Id, It.IsAny<CancellationToken>())).ReturnsAsync(true);
    }

    private AuthorizeCommandHandler Handler() => new(
        _applications.Object,
        _access.Object,
        TestIdpSessions.Reader(_sessions, _keys, _settings, _clock),
        _codes.Object,
        _store,
        _users.Object,
        _tokens.Object,
        _keys,
        new Auth.Infrastructure.Authentication.StepUpTicketService(_keys),
        TestAppMfa.Tickets(),
        TestAppMfa.Policy(),
        _organizations.Object,
        new OrganizationCreatorRoleCheck(new ApplicationRoleUsabilityCheck(_roles.Object, _permissions.Object)),
        new DelegationConsentCheck(_grants.Object, _consents.Object),
        new TestAuthorizationRequestLimits(),
        TestHelpers.CreateOptions(_settings),
        _clock,
        new CapturingLogger<AuthorizeCommandHandler>());

    private static AuthorizeCommand Command(
        string redirectUri = RedirectUri, string? prompt = null, string? createOrganization = null) => new(
        "code", ClientId, redirectUri, Challenge, "S256", "xyz", "idp-token",
        "https://auth.example.com/api/v1/auth/authorize?client_id=MCP", "127.0.0.1", prompt,
        CreateOrganization: createOrganization);

    private static ResumeAuthorizationCommand Resume(string handle, bool denyConsent = false) =>
        new(ClientId, handle, SkipOrganization: false, "idp-token", StepUpTicket: null, "127.0.0.1", DenyConsent: denyConsent);

    /// <summary>The application holds a delegation key: the one actor rule answers its code.</summary>
    private void IsAnActor() =>
        _grants.Setup(r => r.FindActorCodeAsync(_application.Id, It.IsAny<CancellationToken>())).ReturnsAsync(ClientId);

    /// <summary>The person agreed through <paramref name="origins"/> only (none: never agreed).</summary>
    private void AgreedThrough(params string[] origins)
    {
        _consents
            .Setup(r => r.ExistsAsync(_userId, _application.Id, It.IsAny<RedirectOrigin>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, Guid _, RedirectOrigin origin, CancellationToken _) => origins.Contains(origin.Value));
        // What a lookup without the origin would see: any agreement at all.
        _consents
            .Setup(r => r.ExistsForAnyOriginAsync(_userId, _application.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(origins.Length > 0);
    }

    private static Dictionary<string, string> QueryOf(string url) =>
        QueryHelpers.ParseQuery(new Uri(url).Query).ToDictionary(pair => pair.Key, pair => pair.Value.ToString());

    private static string PathOf(string url) => new Uri(url).GetLeftPart(UriPartial.Path);

    [Fact]
    public async Task AnActor_WithoutTheAgreement_SendsThePersonToTheConsentPage_WithAStoredHandle()
    {
        IsAnActor();
        AgreedThrough();

        var result = await Handler().Handle(Command(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        PathOf(result.Value.RedirectUrl).Should().Be($"{Accounts}/delegation-consent");
        var query = QueryOf(result.Value.RedirectUrl);
        query["client_id"].Should().Be(ClientId);
        query["auth_request"].Should().MatchRegex("^[0-9a-f]{64}$");
        query.Should().NotContainKey("returnTo");
        _store.Rows.Should().ContainSingle().Which.RedirectUri.Should().Be(RedirectUri);
        _issued.Should().BeEmpty("no code before the person agrees");
    }

    [Theory]
    [InlineData(true, true, "")]
    [InlineData(true, false, "")]
    [InlineData(false, true, "&login_panel=hidden")]
    [InlineData(false, false, "&login_panel=hidden_no_logo")]
    public async Task TheConsentPage_SaysThatThePanelIsHidden_AndNothingWhileItIsShown(
        bool panelShown, bool logoShown, string added)
    {
        // OI-348: as on every other accounts page of the application.
        IsAnActor();
        AgreedThrough();
        _application.LoadLoginPanel(panelShown, logoShown);

        var url = (await Handler().Handle(Command(), CancellationToken.None)).Value.RedirectUrl;

        url.Should().Be(
            $"{Accounts}/delegation-consent?client_id={ClientId}&auth_request={QueryOf(url)["auth_request"]}{added}");
    }

    [Fact]
    public async Task AnActor_WithoutTheAgreement_StoresTheRequest_EvenWithTheHandleSwitchOff()
    {
        // The page has no legacy shape: its answer is bound to the stored request.
        _settings.AuthorizationRequestHandlesEnabled = false;
        IsAnActor();
        AgreedThrough();

        var result = await Handler().Handle(Command(), CancellationToken.None);

        QueryOf(result.Value.RedirectUrl)["auth_request"].Should().MatchRegex("^[0-9a-f]{64}$");
        QueryOf(result.Value.RedirectUrl).Should().NotContainKey("returnTo");
        _store.Rows.Should().ContainSingle();
    }

    [Fact]
    public async Task AnActor_WithoutTheAgreement_UnderPromptNone_AnswersConsentRequired()
    {
        IsAnActor();
        AgreedThrough();

        var result = await Handler().Handle(Command(prompt: "none"), CancellationToken.None);

        PathOf(result.Value.RedirectUrl).Should().Be(RedirectUri);
        QueryOf(result.Value.RedirectUrl)["error"].Should().Be("consent_required", "OpenID Connect Core §3.1.2.6");
        QueryOf(result.Value.RedirectUrl)["state"].Should().Be("xyz");
        _store.Rows.Should().BeEmpty();
        _issued.Should().BeEmpty();
    }

    [Fact]
    public async Task AnActor_WithTheAgreementForThisProgramsAddress_IssuesACode_AndWritesNothing()
    {
        IsAnActor();
        AgreedThrough("https://app.example.com");

        var result = await Handler().Handle(Command(), CancellationToken.None);

        PathOf(result.Value.RedirectUrl).Should().Be(RedirectUri);
        QueryOf(result.Value.RedirectUrl).Should().ContainKey("code");
        _issued.Should().ContainSingle();
        _store.Rows.Should().BeEmpty();
        _consents.Verify(r => r.ExistsAsync(_userId, _application.Id,
            It.Is<RedirectOrigin>(o => o.Value == "https://app.example.com"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AnActor_AgreedForAnotherProgramOfTheSameApplicationOnly_AsksAgain()
    {
        // Plan §6 case 9: a second program registered on the same application, with the person
        // already signed in to IAM, would otherwise get a code at once.
        IsAnActor();
        AgreedThrough("https://chat.example.com");

        var result = await Handler().Handle(Command(), CancellationToken.None);

        PathOf(result.Value.RedirectUrl).Should().Be($"{Accounts}/delegation-consent");
        _issued.Should().BeEmpty();
    }

    [Fact]
    public async Task AnActor_AgreedThroughTheOtherProgram_LetsThatProgramIn()
    {
        IsAnActor();
        AgreedThrough("https://chat.example.com");

        var result = await Handler().Handle(Command(redirectUri: OtherProgramRedirectUri), CancellationToken.None);

        QueryOf(result.Value.RedirectUrl).Should().ContainKey("code");
    }

    [Fact]
    public async Task AnApplicationThatActsForNobody_IssuesACode_AndReadsNoConsent()
    {
        // The consent store is strict: any read of it fails this test.
        var result = await Handler().Handle(Command(), CancellationToken.None);

        QueryOf(result.Value.RedirectUrl).Should().ContainKey("code");
        _grants.Verify(r => r.FindActorCodeAsync(_application.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task APersonTheApplicationDoesNotAdmit_IsRefused_BeforeAnythingAboutDelegationIsRead()
    {
        // D5: the page, its applications and the fact that this application acts for its users
        // are shown only to someone it admits.
        IsAnActor();
        _access.Setup(r => r.IsUserEntitledAsync(_userId, _application.Id, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await Handler().Handle(Command(), CancellationToken.None);

        QueryOf(result.Value.RedirectUrl)["error"].Should().Be("access_denied");
        _grants.Verify(r => r.FindActorCodeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _store.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task TheConsentStep_ComesBeforeTheOrganizationStep()
    {
        IsAnActor();
        AgreedThrough();
        var roleId = Guid.NewGuid();
        _application.LoadOrganizationCreation(true, roleId);
        _roles.Setup(r => r.GetByIdAsync(roleId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateRole(id: roleId, applicationId: _application.Id, isActive: true));
        _permissions.Setup(r => r.GetRolePermissionsAsync(roleId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([TestHelpers.CreatePermission(code: "mcp:use")]);
        _organizations
            .Setup(r => r.FindOrganizationSetUpForApplicationAsync(_userId, _application.Id, roleId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid?)null);

        var result = await Handler().Handle(Command(createOrganization: "true"), CancellationToken.None);

        PathOf(result.Value.RedirectUrl).Should().Be($"{Accounts}/delegation-consent", "nothing is set up before the person agrees");
        _organizations.Verify(r => r.FindOrganizationSetUpForApplicationAsync(
            It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task TheConsentStep_ComesAfterTheApplicationsFreshnessDemand()
    {
        // REVIEW 196 F4: a session older than the application's window signs in again before
        // anything about delegation is read (the consent store is strict: a read fails this test).
        IsAnActor();
        _application.LoadReauthenticationMaxAge(1);
        _clock.Advance(TimeSpan.FromMinutes(2));

        var result = await Handler().Handle(Command(), CancellationToken.None);

        PathOf(result.Value.RedirectUrl).Should().Be($"{Accounts}/login");
        _grants.Verify(r => r.FindActorCodeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _issued.Should().BeEmpty();
    }

    [Fact]
    public async Task AResumeWhoseSessionIsOlderThanTheStoredMaxAge_SignsInAgain_EvenWithTheAgreement()
    {
        // REVIEW 196 F2: the consent page does not apply the request's max_age; authorize does, on
        // the resume, before any code.
        IsAnActor();
        AgreedThrough("https://app.example.com");
        var handle = RandomNumberGenerator.GetHexString(64, lowercase: true);
        _store.Rows.Add(AuthorizationRequest.Create(
            _keys.Of(handle), _application.Id, ClientId, "code", RedirectUri, Challenge, "S256",
            "xyz", null, maxAge: 60, "openid", createOrganization: false, TimeSpan.FromMinutes(10), _clock.UtcNow));
        _clock.Advance(TimeSpan.FromMinutes(2));

        var resumed = await Handler().Handle(Resume(handle), CancellationToken.None);

        PathOf(resumed.Value.RedirectUrl).Should().Be($"{Accounts}/login");
        _issued.Should().BeEmpty("the session is older than the request's max_age");
    }

    [Fact]
    public async Task AfterAgreeing_TheResumeOfTheSameHandle_IssuesTheCode()
    {
        IsAnActor();
        AgreedThrough();
        var page = await Handler().Handle(Command(), CancellationToken.None);
        var handle = QueryOf(page.Value.RedirectUrl)["auth_request"];

        AgreedThrough("https://app.example.com");
        var resumed = await Handler().Handle(Resume(handle), CancellationToken.None);

        PathOf(resumed.Value.RedirectUrl).Should().Be(RedirectUri);
        QueryOf(resumed.Value.RedirectUrl).Should().ContainKey("code");
        QueryOf(resumed.Value.RedirectUrl)["state"].Should().Be("xyz");
    }

    [Fact]
    public async Task TheConsentPagesNo_EndsTheRequestWithAccessDenied()
    {
        IsAnActor();
        AgreedThrough();
        var page = await Handler().Handle(Command(), CancellationToken.None);
        var handle = QueryOf(page.Value.RedirectUrl)["auth_request"];

        var refused = await Handler().Handle(Resume(handle, denyConsent: true), CancellationToken.None);

        PathOf(refused.Value.RedirectUrl).Should().Be(RedirectUri);
        QueryOf(refused.Value.RedirectUrl)["error"].Should().Be("access_denied");
        QueryOf(refused.Value.RedirectUrl)["state"].Should().Be("xyz");
        _issued.Should().BeEmpty();
    }

    [Fact]
    public async Task TheNo_ForAnApplicationThatAsksNoConsent_IsIgnored()
    {
        // A stored request of an application that acts for nobody: the resume carries the
        // parameter, and the step never runs.
        var handle = RandomNumberGenerator.GetHexString(64, lowercase: true);
        _store.Rows.Add(AuthorizationRequest.Create(
            _keys.Of(handle), _application.Id, ClientId, "code", RedirectUri, Challenge, "S256",
            "xyz", null, null, "openid", createOrganization: false, TimeSpan.FromMinutes(10), _clock.UtcNow));

        var resumed = await Handler().Handle(Resume(handle, denyConsent: true), CancellationToken.None);

        QueryOf(resumed.Value.RedirectUrl).Should().ContainKey("code");
    }

    [Fact]
    public async Task ARedirectUriWhoseOriginCannotBeKept_IsRefused_NeverCutShort()
    {
        // "https://" (8) + a 288-character host + ":8443" (5): one character over the column.
        var labels = string.Join('.', Enumerable.Repeat(new string('a', 59), 4)) + "." + new string('b', 48);
        labels.Should().HaveLength(288);
        var longRedirect = $"https://{labels}:8443/cb";
        _application.LoadRedirectUris([RedirectUri, longRedirect]);
        IsAnActor();

        var result = await Handler().Handle(Command(redirectUri: longRedirect), CancellationToken.None);

        PathOf(result.Value.RedirectUrl).Should().Be(longRedirect);
        QueryOf(result.Value.RedirectUrl)["error"].Should().Be("access_denied");
        _store.Rows.Should().BeEmpty();
        _issued.Should().BeEmpty();
    }

    /// <summary>The table as the handler sees it: rows by handle hash, live until they expire.</summary>
    private sealed class InMemoryRequests : IAuthorizationRequestRepository
    {
        public List<AuthorizationRequest> Rows { get; } = [];

        public Task<PendingRequestRefusal?> TryCreateAsync(
            AuthorizationRequest request, PendingRequestCeiling ceiling, CancellationToken cancellationToken)
        {
            Rows.Add(request);
            return Task.FromResult<PendingRequestRefusal?>(null);
        }

        public Task CompleteAsync(Guid id, Guid userId, int ceiling, DateTime nowUtc, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<AuthorizationRequest?> GetLiveByHandleHashAsync(
            CredentialHashCandidates candidates, DateTime nowUtc, CancellationToken cancellationToken) =>
            Task.FromResult(Rows.SingleOrDefault(row => candidates.Contains(row.HandleHash) && row.ExpiresAt > nowUtc));

        public Task ClearCreateOrganizationAsync(Guid id, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<int> CleanupExpiredAsync(DateTime olderThanUtc, int batchSize, CancellationToken cancellationToken) =>
            Task.FromResult(0);
    }
}
