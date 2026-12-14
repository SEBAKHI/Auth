using System.Security.Cryptography;
using System.Text.Json;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Authorize;
using Auth.Application.Features.Authentication.DelegationConsents;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Access;
using Auth.Domain.ValueObjects;
using Auth_API.Modules.AuditLog.EventHandlers;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.Authentication.DelegationConsents;

/// <summary>
/// OI-293 P5 (C4, C5, C6): the consent page's two endpoints behind the controller. Both are bound
/// to the running sign-in request through the shared check (<see cref="PendingAuthorizationSignIn"/>,
/// without the organization step's leniency); the agreement is written from the stored request and
/// the single sign-on session only, once.
/// </summary>
public class DelegationConsentPageHandlerTests
{
    private const string ClientId = "MCP";
    private const string RedirectUri = "https://Chat.Example.com:443/callback";
    private const string Origin = "https://chat.example.com";
    private const string Cookie = "idp-token";

    private readonly FakeCredentialHasher _keys = new();
    private readonly Mock<IIdpSessionRepository> _sessions = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IAuthorizationRequestRepository> _requests = new();
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IApplicationAccessRepository> _access = new();
    private readonly Mock<IApplicationDelegationGrantRepository> _grants = new();
    private readonly Mock<IDelegationConsentRepository> _consents = new();
    private readonly Mock<IPublisher> _publisher = new();
    private readonly Mock<IApplicationMfaPolicy> _mfa = new();
    private readonly List<string> _calls = [];
    private readonly AdjustableTimeProvider _clock = new();
    private readonly SignInAllowanceSpy _signInAllowance = new();
    private readonly IdentityProviderSettings _settings = new();
    private readonly List<DelegationConsent> _written = [];
    private readonly List<(DelegationConsentGrantedEvent Event, CancellationToken Token)> _published = [];
    private readonly User _user;
    private readonly Auth.Domain.Entities.Application _application;
    private readonly string _handle = RandomNumberGenerator.GetHexString(64, lowercase: true);
    private IdpSession _session;

    public DelegationConsentPageHandlerTests()
    {
        // One instant for the whole test: the time the agreement is stored is asserted exactly.
        _clock.Advance(TimeSpan.Zero);
        _keys.MapAll(value => $"hash:{value}");
        _user = TestHelpers.CreateUser(email: "person@example.com");
        _application = TestHelpers.CreateApplication(code: ClientId, name: "Assistant");
        _application.LoadRedirectUris([RedirectUri]);
        // Signed in five minutes ago: well inside the browser session's idle limit (30 minutes by
        // default), so the session is live and every "sign in first" below is the rule's answer.
        _session = SessionCreatedAt(_clock.UtcNow.AddMinutes(-5));
        _mfa.Setup(p => p.EvaluateAsync(It.IsAny<bool>(), It.IsAny<Guid>(), It.IsAny<AuthenticationMethods>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApplicationMfaRequirement.None);
        _users.Setup(r => r.GetByIdAsync(_user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_user);
        _applications.Setup(r => r.GetByIdAsync(_application.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_application);
        _access.Setup(r => r.IsUserEntitledAsync(_user.Id, _application.Id, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _grants.Setup(r => r.FindActorCodeAsync(_application.Id, It.IsAny<CancellationToken>())).ReturnsAsync(ClientId);
        _grants.Setup(r => r.ListTargetsForUserAsync(_application.Id, _user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new DelegationTargetRow { ApplicationId = Guid.NewGuid(), Code = "CRM", Name = "Customers" }]);
        _consents
            .Setup(r => r.TryAddAsync(It.IsAny<DelegationConsent>(), It.IsAny<CancellationToken>()))
            .Callback<DelegationConsent, CancellationToken>((consent, _) =>
            {
                _written.Add(consent);
                _calls.Add("write");
            })
            .ReturnsAsync(true);
        _publisher
            .Setup(p => p.Publish(It.IsAny<DelegationConsentGrantedEvent>(), It.IsAny<CancellationToken>()))
            .Callback<DelegationConsentGrantedEvent, CancellationToken>((e, token) =>
            {
                _published.Add((e, token));
                _calls.Add("publish");
            })
            .Returns(Task.CompletedTask);
        Store(ClientId, prompt: null, createdAt: _clock.UtcNow.AddMinutes(-1));
    }

    private IdpSession SessionCreatedAt(DateTime createdAt)
    {
        var session = new IdpSession(Guid.NewGuid(), _user.Id, "idp-hash", createdAt, createdAt.AddDays(7), null, null, null);
        _keys.Map(Cookie, "idp-hash");
        _sessions
            .Setup(r => r.GetByTokenHashAsync(FakeCredentialHasher.CandidatesOf("idp-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(session);
        return session;
    }

    /// <summary>The live request the handle names, for <paramref name="clientId"/>.</summary>
    private AuthorizationRequest Store(string clientId, string? prompt, DateTime createdAt, TimeSpan? lifetime = null)
    {
        var stored = AuthorizationRequest.Create(
            _keys.Of(_handle), _application.Id, clientId, "code", RedirectUri, new string('a', 43), "S256",
            "xyz", prompt, null, "openid", createOrganization: false, lifetime ?? TimeSpan.FromMinutes(10), createdAt);
        _requests
            .Setup(r => r.GetLiveByHandleHashAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CredentialHashCandidates candidates, DateTime _, CancellationToken _) =>
                candidates.Contains(stored.HandleHash) ? stored : null);
        return stored;
    }

    private DelegationConsentPage Page() => new(
        new PendingAuthorizationSignIn(
            TestIdpSessions.Reader(_sessions, _keys, _settings, _clock), _keys, _users.Object, _requests.Object,
            TestHelpers.CreateOptions(_settings), _clock, NullLogger<PendingAuthorizationSignIn>.Instance),
        _applications.Object, _access.Object, _grants.Object, _mfa.Object, TestHelpers.CreateOptions(_settings), _clock,
        NullLogger<DelegationConsentPage>.Instance);

    private Task<ErrorOr<DelegationConsentStateResult>> Get(string? cookie = Cookie, string? clientId = ClientId, string? handle = null) =>
        new GetDelegationConsentQueryHandler(Page(), _grants.Object)
            .Handle(new GetDelegationConsentQuery(cookie, clientId, handle ?? _handle), CancellationToken.None);

    private Task<ErrorOr<GrantDelegationConsentResult>> Post(string? cookie = Cookie, string? clientId = ClientId, string? handle = null) =>
        new GrantDelegationConsentCommandHandler(Page(), _consents.Object, _publisher.Object, _clock, _signInAllowance,
                NullLogger<GrantDelegationConsentCommandHandler>.Instance)
            .Handle(new GrantDelegationConsentCommand(cookie, clientId, handle ?? _handle, "203.0.113.9"), CancellationToken.None);

    /// <summary>Both endpoints, as "sign in first" or not, and whether anything was written.</summary>
    private async Task<(bool GetSignIn, bool PostSignIn)> BothAnswer(string? cookie = Cookie, string? clientId = ClientId, string? handle = null)
    {
        var get = await Get(cookie, clientId, handle);
        var post = await Post(cookie, clientId, handle);
        get.IsError.Should().BeFalse();
        post.IsError.Should().BeFalse();
        return (get.Value.SignInRequired, post.Value.SignInRequired);
    }

    private void NothingWritten()
    {
        _consents.Verify(r => r.TryAddAsync(It.IsAny<DelegationConsent>(), It.IsAny<CancellationToken>()), Times.Never);
        _published.Should().BeEmpty();
    }

    // --- C6: bound to the running request ---

    [Fact]
    public async Task WithoutASession_BothAnswerSignIn_AndNothingIsWritten()
    {
        (await BothAnswer(cookie: null)).Should().Be((true, true));
        NothingWritten();
    }

    [Fact]
    public async Task WithoutAHandle_BothAnswerSignIn_UnlikeTheOrganizationStep()
    {
        (await BothAnswer(handle: "")).Should().Be((true, true));
        NothingWritten();
    }

    [Theory]
    [InlineData("not-a-handle")]
    [InlineData("ABCDEF")]
    public async Task WithAMalformedHandle_BothAnswerSignIn(string handle)
    {
        (await BothAnswer(handle: handle)).Should().Be((true, true));
        NothingWritten();
    }

    [Fact]
    public async Task WithAHandleThatNamesNoLiveRequest_BothAnswerSignIn()
    {
        (await BothAnswer(handle: RandomNumberGenerator.GetHexString(64, lowercase: true))).Should().Be((true, true));
        NothingWritten();
    }

    [Fact]
    public async Task WithAnExpiredRequest_BothAnswerSignIn()
    {
        Store(ClientId, prompt: null, createdAt: _clock.UtcNow.AddMinutes(-20), lifetime: TimeSpan.FromMinutes(10));

        (await BothAnswer()).Should().Be((true, true));
        NothingWritten();
    }

    [Fact]
    public async Task WithAnotherClientsRequest_BothAnswerSignIn()
    {
        Store("OTHER", prompt: null, createdAt: _clock.UtcNow.AddMinutes(-1));

        (await BothAnswer()).Should().Be((true, true));
        NothingWritten();
    }

    [Fact]
    public async Task ForARequestThatDemandedASignIn_ASignInMadeBeforeIt_AnswersSignIn()
    {
        Store(ClientId, prompt: "login", createdAt: _clock.UtcNow.AddMinutes(-1));

        (await BothAnswer()).Should().Be((true, true), "the session predates the request that demanded a fresh sign-in");
        NothingWritten();
    }

    [Fact]
    public async Task ForARequestThatDemandedASignIn_ASignInAfterIt_WithinTheWindow_Answers()
    {
        Store(ClientId, prompt: "login", createdAt: _clock.UtcNow.AddMinutes(-2));
        _session = SessionCreatedAt(_clock.UtcNow.AddMinutes(-1));

        (await BothAnswer()).Should().Be((false, false));
    }

    [Fact]
    public async Task ForAPersonTheApplicationNoLongerAdmits_BothAnswerSignIn()
    {
        _access.Setup(r => r.IsUserEntitledAsync(_user.Id, _application.Id, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        (await BothAnswer()).Should().Be((true, true));
        NothingWritten();
        _grants.Verify(r => r.ListTargetsForUserAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never,
            "the applications it acts in are shown only to someone it admits");
    }

    [Fact]
    public async Task ForAnApplicationThatNoLongerActsForItsUsers_BothAnswerSignIn()
    {
        _grants.Setup(r => r.FindActorCodeAsync(_application.Id, It.IsAny<CancellationToken>())).ReturnsAsync((string?)null);

        (await BothAnswer()).Should().Be((true, true));
        NothingWritten();
    }

    // --- What authorize checked before the consent step (review of PR 196, finding 1) ---

    [Fact]
    public async Task ASessionShortOfTheApplicationsSecondStep_UnderEnforce_AnswersSignIn_BeforeItsAdmissionIsRead()
    {
        // A stolen one-factor cookie must neither list the applications nor agree in the person's name.
        _settings.ApplicationMfaEnforcement = nameof(ApplicationMfaEnforcementMode.Enforce);
        _mfa.Setup(p => p.EvaluateAsync(It.IsAny<bool>(), _user.Id, It.IsAny<AuthenticationMethods>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApplicationMfaRequirement.StepUp);

        (await BothAnswer()).Should().Be((true, true));
        NothingWritten();
        _access.Verify(r => r.IsUserEntitledAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _grants.Verify(r => r.ListTargetsForUserAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ASessionShortOfTheApplicationsSecondStep_UnderMonitor_Answers_AsAuthorizeLetsItThrough()
    {
        _settings.ApplicationMfaEnforcement = nameof(ApplicationMfaEnforcementMode.Monitor);
        _mfa.Setup(p => p.EvaluateAsync(It.IsAny<bool>(), _user.Id, It.IsAny<AuthenticationMethods>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApplicationMfaRequirement.StepUp);

        (await BothAnswer()).Should().Be((false, false));
    }

    [Fact]
    public async Task ASignInOlderThanTheApplicationsWindow_AnswersSignIn()
    {
        _application.LoadReauthenticationMaxAge(1);

        (await BothAnswer()).Should().Be((true, true), "the session's sign-in is five minutes old");
        NothingWritten();
    }

    [Fact]
    public async Task ASignInOlderThanTheRequestsMaxAge_MayStillAgree()
    {
        // Whoever starts a request chooses max_age, so it guards nothing here; authorize applies it
        // again on the resume, before any code (REVIEW 196 F2).
        var stored = AuthorizationRequest.Create(
            _keys.Of(_handle), _application.Id, ClientId, "code", RedirectUri, new string('a', 43), "S256",
            "xyz", null, maxAge: 60, "openid", createOrganization: false, TimeSpan.FromMinutes(10), _clock.UtcNow.AddMinutes(-1));
        _requests
            .Setup(r => r.GetLiveByHandleHashAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(stored);

        (await BothAnswer()).Should().Be((false, false));
        _written.Should().ContainSingle();
    }

    [Fact]
    public async Task ForARequestWhoseRedirectUriIsNoLongerRegistered_BothAnswerSignIn_AndNothingIsWritten()
    {
        // An administrator removed the address after the request was stored (REVIEW 196 F3).
        _application.LoadRedirectUris(["https://other.example.com/cb"]);

        (await BothAnswer()).Should().Be((true, true));
        NothingWritten();
    }

    [Fact]
    public async Task ARequestThroughAServerSideRedirectUri_IsStillRegistered()
    {
        _application.LoadRedirectUris([]);
        _application.LoadConfidentialRedirectUris([RedirectUri]);

        (await BothAnswer()).Should().Be((false, false));
    }

    [Fact]
    public async Task ASignInWithinTheWindowAndMaxAge_Answers()
    {
        _application.LoadReauthenticationMaxAge(10);

        (await BothAnswer()).Should().Be((false, false));
    }

    [Theory]
    [InlineData(null, null, 100_000, false)]
    [InlineData(10, null, 599, false)]
    [InlineData(10, null, 601, true)]
    [InlineData(null, 60, 61, true)]
    [InlineData(10, 60, 61, true)]
    [InlineData(1, 600, 61, true)]
    [InlineData(10, 600, 599, false)]
    public void SessionFreshness_TakesTheStricterOfTheWindowAndMaxAge(int? windowMinutes, int? maxAgeSeconds, int ageSeconds, bool tooOld)
    {
        var now = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

        SessionFreshness.IsTooOld(now.AddSeconds(-ageSeconds), now, windowMinutes, maxAgeSeconds).Should().Be(tooOld);
    }

    // --- C6: the one check, and the rule each step takes ---

    private PendingAuthorizationSignIn SharedCheck() => new(
        TestIdpSessions.Reader(_sessions, _keys, _settings, _clock), _keys, _users.Object, _requests.Object,
        TestHelpers.CreateOptions(_settings), _clock, NullLogger<PendingAuthorizationSignIn>.Instance);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-handle")]
    public async Task TheSharedCheck_RefusesAPageWithoutAUsableHandle_UnderTheConsentPagesRule(string? handle)
    {
        var step = await SharedCheck().ResolveAsync(
            Cookie, ClientId, handle, PendingRequestHandleRule.Required, IdpSessionReadMode.Inspect, "test", CancellationToken.None);

        step.Should().BeNull("the consent page's answer must be bound to the request it was shown for");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-handle")]
    public async Task TheSharedCheck_KeepsTheOrganizationStepsLeniency_UnderItsRule(string? handle)
    {
        var step = await SharedCheck().ResolveAsync(
            Cookie, ClientId, handle, PendingRequestHandleRule.MayBeAbsent, IdpSessionReadMode.Inspect, "test", CancellationToken.None);

        step.Should().NotBeNull();
        step!.User.Should().Be(_user);
        step.Request.Should().BeNull();
    }

    [Fact]
    public async Task TheSharedCheck_WithALiveHandle_GivesTheStoredRequest_UnderEitherRule()
    {
        foreach (var rule in new[] { PendingRequestHandleRule.Required, PendingRequestHandleRule.MayBeAbsent })
        {
            var step = await SharedCheck().ResolveAsync(
                Cookie, ClientId, _handle, rule, IdpSessionReadMode.Inspect, "test", CancellationToken.None);

            step!.Request.Should().NotBeNull(rule.ToString());
            step.Request!.RedirectUri.Should().Be(RedirectUri);
        }
    }

    // --- C4: what the page shows ---

    [Fact]
    public async Task Get_ShowsTheProgramsOrigin_TheApplication_TheAccount_AndTheApplicationsItActsIn()
    {
        var result = await Get();

        result.Value.SignInRequired.Should().BeFalse();
        var state = result.Value.State!;
        state.ProgramOrigin.Should().Be(Origin, "the origin of the stored request's redirect URI");
        state.ApplicationName.Should().Be("Assistant");
        state.Email.Should().Be("person@example.com");
        state.Applications.Should().Equal(new DelegationConsentTarget("CRM", "Customers"));
        _grants.Verify(r => r.ListTargetsForUserAsync(_application.Id, _user.Id, It.IsAny<CancellationToken>()), Times.Once);
        NothingWritten();
    }

    // --- C5: agreeing ---

    [Fact]
    public async Task Post_KeepsTheAgreement_ForThePersonOfTheSession_AndTheStoredRequestsApplicationAndOrigin()
    {
        var result = await Post();

        result.Value.SignInRequired.Should().BeFalse();
        var written = _written.Should().ContainSingle().Subject;
        written.UserId.Should().Be(_user.Id);
        written.ApplicationId.Should().Be(_application.Id);
        written.RedirectOrigin.Should().Be(Origin);
        written.GrantedAt.Should().Be(_clock.UtcNow);
    }

    [Fact]
    public async Task Post_AuditsTheAgreementOnce_AfterTheWrite_WithANoneToken()
    {
        await Post();

        var (published, token) = _published.Should().ContainSingle().Subject;
        published.UserId.Should().Be(_user.Id);
        published.ApplicationId.Should().Be(_application.Id);
        published.ApplicationCode.Should().Be(ClientId);
        published.RedirectOrigin.Should().Be(Origin);
        published.IpAddress.Should().Be("203.0.113.9");
        published.EventId.Should().NotBeEmpty();
        token.Should().Be(CancellationToken.None, "the agreement is stored: a client gone now must not cancel its audit");
        _calls.Should().Equal(["write", "publish"], "the event reports a write that happened");
    }

    [Fact]
    public async Task Post_OfAnAgreementAlreadyKept_WritesAndAuditsNothingMore()
    {
        _consents.Setup(r => r.TryAddAsync(It.IsAny<DelegationConsent>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await Post();

        result.Value.SignInRequired.Should().BeFalse("204 either way");
        _published.Should().BeEmpty();
    }

    [Fact]
    public void TheCommand_CarriesNoOriginApplicationOrPerson_OnlyTheRequestAndTheSession()
    {
        typeof(GrantDelegationConsentCommand).GetProperties().Select(p => p.Name)
            .Except(["EqualityContract"])
            .Should().BeEquivalentTo(["IdpSessionToken", "ClientId", "AuthorizationRequestHandle", "IpAddress"]);
        typeof(Auth_API.Modules.Authentication.Contracts.GrantDelegationConsentRequest).GetProperties().Select(p => p.Name)
            .Should().BeEquivalentTo(["ClientId", "AuthRequest"]);
    }

    // --- the audit row ---

    [Fact]
    public async Task TheAuditHandler_FilesTheAgreement_UnderThePersonAndTheApplication()
    {
        var audits = new Mock<IAuditLogRepository>();
        AuditLog? row = null;
        audits.Setup(r => r.CreateAsync(It.IsAny<AuditLog>(), It.IsAny<CancellationToken>()))
            .Callback<AuditLog, CancellationToken>((log, _) => row = log)
            .Returns(Task.CompletedTask);
        var applicationId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        await new DelegationConsentGrantedAuditEventHandler(audits.Object, NullLogger<DelegationConsentGrantedAuditEventHandler>.Instance)
            .Handle(new DelegationConsentGrantedEvent(Guid.NewGuid(), userId, applicationId, ClientId, Origin, "203.0.113.9", DateTimeOffset.UtcNow),
                CancellationToken.None);

        row.Should().NotBeNull();
        row!.Action.Should().Be("delegation.consent.granted");
        row.Action.Should().Be(AuditActions.DelegationConsentGranted);
        row.ActionType.Should().Be(AuditActionTypes.Authentication);
        AuditActions.ByCode[AuditActions.DelegationConsentGranted].Should().Be(AuditActionTypes.Authentication);
        row.UserId.Should().Be(userId, "the person's audit tab filters on the subject");
        row.PerformedBy.Should().Be(userId);
        row.ApplicationId.Should().Be(applicationId);
        row.IpAddress.Should().Be("203.0.113.9");
        using var details = JsonDocument.Parse(row.AdditionalData!);
        details.RootElement.GetProperty("redirectOrigin").GetString().Should().Be(Origin);
        details.RootElement.GetProperty("applicationCode").GetString().Should().Be(ClientId);
    }

    [Fact]
    public async Task TheAuditHandler_NeverLetsAFailureReachThePublisher()
    {
        var audits = new Mock<IAuditLogRepository>();
        audits.Setup(r => r.CreateAsync(It.IsAny<AuditLog>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database down"));
        var log = new CapturingLogger<DelegationConsentGrantedAuditEventHandler>();

        var act = () => new DelegationConsentGrantedAuditEventHandler(audits.Object, log)
            .Handle(new DelegationConsentGrantedEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), ClientId, Origin, null, DateTimeOffset.UtcNow),
                CancellationToken.None);

        await act.Should().NotThrowAsync();
        log.Entries.Should().ContainSingle(entry => entry.Level == LogLevel.Error);
    }

    // --- OI-326 B1: the sign-in allowance ---

    [Fact]
    public async Task Post_Granted_MarksTheSuccess_AgainToo()
    {
        await Post();
        await Post();

        _signInAllowance.SecretsAccepted.Should().Be(2, "granted now, or already: the success path, each time");
        _signInAllowance.AccountsNamed.Should().HaveCount(2, "each names the person its single sign-on session proved")
            .And.Subject.Distinct().Should().ContainSingle();
    }

    [Fact]
    public async Task Post_WithoutASession_MarksNothing()
    {
        (await Post(cookie: null)).Value.SignInRequired.Should().BeTrue();

        _signInAllowance.SecretsAccepted.Should().Be(0);
    }
}
