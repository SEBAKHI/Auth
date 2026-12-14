using System.Text.Json;
using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.Features.Organizations.OrganizationSetup;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Organizations;
using Auth_API.Tests.Helpers;
using MediatR;
using Microsoft.Extensions.Logging;
using Auth.Domain.ValueObjects;

namespace Auth_API.Tests.Organizations;

/// <summary>
/// The organization-creation step (OI-63): who it acts for, the order of its
/// checks, the code it generates, and what it publishes. The transaction itself
/// is guarded in <c>OrganizationProvisioningSqlTests</c>.
/// </summary>
public class OrganizationSetupHandlerTests
{
    private const string ClientId = "SHOP";
    private const string IdpToken = "idp-token";

    private readonly Mock<IIdpSessionRepository> _idpSessions = new();
    private readonly FakeCredentialHasher _keys = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IRoleRepository> _roles = new();
    private readonly Mock<IPermissionRepository> _permissions = new();
    private readonly Mock<IOrganizationRepository> _organizations = new();
    private readonly Mock<IPublisher> _publisher = new();
    private readonly OrganizationSettings _settings = new();
    private readonly List<string> _calls = [];

    private readonly Auth.Domain.Entities.Application _application;
    private readonly Guid _creatorRoleId = Guid.NewGuid();
    private readonly Guid _ownerRoleId = Guid.NewGuid();
    private User _user = TestHelpers.CreateUser();

    public OrganizationSetupHandlerTests()
    {
        _application = TestHelpers.CreateApplication(code: ClientId, accessMode: ApplicationAccessMode.Everyone);
        _application.LoadOrganizationCreation(true, _creatorRoleId);
        _applications.Setup(r => r.GetByCodeAsync(ClientId, It.IsAny<CancellationToken>())).ReturnsAsync(_application);

        _roles.Setup(r => r.GetByIdAsync(_creatorRoleId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateRole(id: _creatorRoleId, applicationId: _application.Id));
        _permissions.Setup(r => r.GetRolePermissionsAsync(_creatorRoleId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([TestHelpers.CreatePermission(code: "shop:customers:manage")]);
        _roles.Setup(r => r.GetByCodeAsync((Guid?)null, OrganizationRoleCodes.Owner, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateRole(id: _ownerRoleId, code: OrganizationRoleCodes.Owner));

        _keys.Map(IdpToken, "idp-hash");
        SignIn(_user);

        _publisher
            .Setup(p => p.Publish(It.IsAny<OrganizationProvisionedForApplicationEvent>(), It.IsAny<CancellationToken>()))
            .Callback(() => _calls.Add("publish"))
            .Returns(Task.CompletedTask);
    }

    private void SignIn(User user)
    {
        _user = user;
        var session = new IdpSession(
            Guid.NewGuid(), user.Id, "idp-hash", DateTime.UtcNow, DateTime.UtcNow.AddDays(7), null, null, null);
        _idpSessions.Setup(r => r.GetByTokenHashAsync(FakeCredentialHasher.CandidatesOf("idp-hash"), It.IsAny<CancellationToken>())).ReturnsAsync(session);
        _users.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);
    }

    private OrganizationSetupSession Session() => new(
        TestIdpSessions.Reader(_idpSessions, _keys, _idpSettings, _clock), _keys, _users.Object, _applications.Object,
        new OrganizationCreatorRoleCheck(new ApplicationRoleUsabilityCheck(_roles.Object, _permissions.Object)),
        _mfaPolicy.Object, _authorizationRequests.Object, TestHelpers.CreateOptions(_idpSettings), _clock,
        _sessionLog);

    private SetUpOrganizationCommandHandler Handler() => new(
        Session(), _organizations.Object, _roles.Object, _publisher.Object,
        TestHelpers.CreateOptions(_settings), _signInAllowance, _stepLog);

    private GetOrganizationSetupQueryHandler QueryHandler() => new(
        Session(), _organizations.Object, TestHelpers.CreateOptions(_settings));

    private List<OrganizationProvisioningRequest> ProvisionAnswers(params OrganizationProvisioningOutcome[] outcomes)
    {
        var requests = new List<OrganizationProvisioningRequest>();
        var queue = new Queue<OrganizationProvisioningOutcome>(outcomes);
        _organizations
            .Setup(r => r.ProvisionForApplicationAsync(It.IsAny<OrganizationProvisioningRequest>(), It.IsAny<CancellationToken>()))
            .Callback((OrganizationProvisioningRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                _calls.Add("commit");
            })
            .ReturnsAsync(() => queue.Dequeue());
        return requests;
    }

    private static SetUpOrganizationCommand Create(string? token = IdpToken, string? clientId = ClientId, string name = "شركة المتجر") =>
        new(token, clientId, name, null);

    private void VerifyNothingWritten() =>
        _organizations.Verify(
            r => r.ProvisionForApplicationAsync(It.IsAny<OrganizationProvisioningRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unknown-cookie")]
    public async Task WithoutAUsableSession_TheAnswerIsSignIn_AndNothingIsWritten(string? token)
    {
        var result = await Handler().Handle(Create(token: token), CancellationToken.None);

        result.Value.SignInRequired.Should().BeTrue();
        VerifyNothingWritten();
    }

    [Fact]
    public async Task ARevokedSession_IsNoSession()
    {
        var session = new IdpSession(
            Guid.NewGuid(), _user.Id, "idp-hash", DateTime.UtcNow, DateTime.UtcNow.AddDays(7), null, null, null);
        session.Revoke();
        _idpSessions.Setup(r => r.GetByTokenHashAsync(FakeCredentialHasher.CandidatesOf("idp-hash"), It.IsAny<CancellationToken>())).ReturnsAsync(session);

        var result = await Handler().Handle(Create(), CancellationToken.None);

        result.Value.SignInRequired.Should().BeTrue();
        VerifyNothingWritten();
    }

    [Theory]
    [InlineData("unknown client")]
    [InlineData("not allowed")]
    [InlineData("restricted")]
    [InlineData("inactive application")]
    [InlineData("role of another application")]
    public async Task AnApplicationNotOffering_IsCreationFromApplicationUnavailable(string unavailable)
    {
        var clientId = ClientId;
        switch (unavailable)
        {
            case "unknown client": clientId = "NOPE"; break;
            case "not allowed": _application.LoadOrganizationCreation(false, _creatorRoleId); break;
            case "restricted":
                _application.Update(_application.Name, null, null, null, null, null, false, false, false, 60, 5,
                    ApplicationAccessMode.Restricted, Guid.NewGuid());
                break;
            case "inactive application": _application.Deactivate(Guid.NewGuid()); break;
            case "role of another application":
                _roles.Setup(r => r.GetByIdAsync(_creatorRoleId, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(TestHelpers.CreateRole(id: _creatorRoleId, applicationId: Guid.NewGuid()));
                break;
        }

        var result = await Handler().Handle(Create(clientId: clientId), CancellationToken.None);

        result.FirstError.Code.Should().Be("Organization.CreationFromApplicationUnavailable");
        VerifyNothingWritten();
    }

    [Fact]
    public async Task AnUnprovenEmail_IsRefused_BeforeAnyOrganizationExists()
    {
        SignIn(TestHelpers.CreateUser(emailConfirmed: false));

        var result = await Handler().Handle(Create(), CancellationToken.None);

        result.FirstError.Code.Should().Be("User.EmailNotConfirmed");
        VerifyNothingWritten();
    }

    [Fact]
    public async Task Create_SendsOneRequest_WithAnAsciiCode_TheUsersEmail_AndTheConfiguredRoles()
    {
        _settings.MaxSelfServiceOrganizationsPerUser = 3;
        var requests = ProvisionAnswers(new OrganizationProvisioningOutcome(OrganizationProvisioningStatus.Provisioned, Guid.NewGuid(), true));

        var result = await Handler().Handle(Create(name: "  شركة المتجر  "), CancellationToken.None);

        result.IsError.Should().BeFalse();
        var request = requests.Should().ContainSingle().Subject;
        request.NewOrganization!.Code.Should().MatchRegex("^org-[a-z2-7]{10}$",
            "an ASCII code that never comes from the (possibly Arabic) name");
        request.NewOrganization.Name.Should().Be("شركة المتجر");
        request.NewOrganization.IsAutoCreated.Should().BeFalse();
        request.NewOrganization.OwnerId.Should().Be(_user.Id);
        request.NewOrganization.ContactEmail.Value.Should().Be(_user.Email.Value);
        request.UserId.Should().Be(_user.Id);
        request.ApplicationId.Should().Be(_application.Id);
        request.CreatorRoleId.Should().Be(_creatorRoleId);
        request.OwnerRoleId.Should().Be(_ownerRoleId);
        request.MaxSelfServiceOrganizations.Should().Be(3);
        request.ExistingOrganizationId.Should().BeNull();
    }

    [Fact]
    public void GeneratedCodes_PassTheConsolesOwnCodeRule()
    {
        var codes = Enumerable.Range(0, 200).Select(_ => SetUpOrganizationCommandHandler.GenerateCode()).ToList();

        codes.Should().HaveCount(200).And.OnlyContain(code =>
            System.Text.RegularExpressions.Regex.IsMatch(code, "^org-[a-z2-7]{10}$") && code.Length <= 50);
        codes.Distinct().Should().HaveCount(200);
    }

    [Fact]
    public async Task Provisioned_PublishesTheEventOnce_AfterTheCommit()
    {
        var organizationId = Guid.NewGuid();
        ProvisionAnswers(new OrganizationProvisioningOutcome(OrganizationProvisioningStatus.Provisioned, organizationId, true));

        var result = await Handler().Handle(Create(), CancellationToken.None);

        result.Value.OrganizationId.Should().Be(organizationId);
        _calls.Should().Equal(["commit", "publish"]);
        _publisher.Verify(p => p.Publish(
                It.Is<OrganizationProvisionedForApplicationEvent>(e =>
                    e.OrganizationId == organizationId && e.UserId == _user.Id
                    && e.ApplicationId == _application.Id && e.CreatorRoleId == _creatorRoleId
                    && e.OrganizationCreated),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ThePlatformSwitchOff_DoesNotStopCreationFromAnApplication()
    {
        // Owner decision D-46-1 (b), 2026-10-05: Organizations:AllowSelfServiceCreation
        // governs the console's and the accounts app's "Create organization" only.
        // Creation from an application is governed by that application's own
        // setting. Pinned so that changing it is a deliberate decision, not a
        // side effect.
        _settings.AllowSelfServiceCreation = false;
        _organizations.Setup(r => r.CountSelfServiceOwnedAsync(_user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(0);
        _organizations
            .Setup(r => r.GetOrganizationSetupCandidatesAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var requests = ProvisionAnswers(new OrganizationProvisioningOutcome(OrganizationProvisioningStatus.Provisioned, Guid.NewGuid(), true));

        var state = await QueryHandler().Handle(new GetOrganizationSetupQuery(IdpToken, ClientId), CancellationToken.None);
        var result = await Handler().Handle(Create(), CancellationToken.None);

        state.Value.State!.CanCreate.Should().BeTrue("the switch does not close the application path");
        result.IsError.Should().BeFalse("the switch does not close the application path");
        requests.Should().ContainSingle().Which.NewOrganization.Should().NotBeNull();
    }

    [Fact]
    public async Task WithShippedDefaults_TheApplicationPathStillProvisions()
    {
        // OI-78: the platform switch now ships closed. Nothing is set here, so this
        // is a fresh deployment with no override: the application path provisions.
        _settings.AllowSelfServiceCreation.Should().BeFalse("the shipped default is closed");
        _organizations.Setup(r => r.CountSelfServiceOwnedAsync(_user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(0);
        _organizations
            .Setup(r => r.GetOrganizationSetupCandidatesAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var requests = ProvisionAnswers(new OrganizationProvisioningOutcome(OrganizationProvisioningStatus.Provisioned, Guid.NewGuid(), true));

        var result = await Handler().Handle(Create(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        requests.Should().ContainSingle().Which.NewOrganization.Should().NotBeNull();
    }

    [Fact]
    public async Task ACodeCollision_RetriesWithAnotherCode()
    {
        var requests = ProvisionAnswers(
            new(OrganizationProvisioningStatus.CodeTaken),
            new(OrganizationProvisioningStatus.Provisioned, Guid.NewGuid(), true));

        var result = await Handler().Handle(Create(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        requests.Should().HaveCount(2);
        requests[0].NewOrganization!.Code.Should().NotBe(requests[1].NewOrganization!.Code);
    }

    [Fact]
    public async Task AtTheLimit_TheAnswerIsSelfServiceLimitReached_AndNothingIsPublished()
    {
        ProvisionAnswers(new OrganizationProvisioningOutcome(OrganizationProvisioningStatus.LimitReached));

        var result = await Handler().Handle(Create(), CancellationToken.None);

        result.FirstError.Code.Should().Be("Organization.SelfServiceLimitReached");
        _calls.Should().NotContain("publish");
    }

    [Fact]
    public async Task ASecondCall_ReturnsTheSameOrganization_AndPublishesNothing()
    {
        var organizationId = Guid.NewGuid();
        ProvisionAnswers(new OrganizationProvisioningOutcome(OrganizationProvisioningStatus.AlreadySetUp, organizationId));

        var result = await Handler().Handle(Create(), CancellationToken.None);

        result.Value.SignInRequired.Should().BeFalse();
        result.Value.OrganizationId.Should().Be(organizationId);
        _calls.Should().NotContain("publish");
    }

    [Fact]
    public async Task UseExisting_AsksForThatOrganization_WithoutCreatingOne()
    {
        var organizationId = Guid.NewGuid();
        var requests = ProvisionAnswers(new OrganizationProvisioningOutcome(OrganizationProvisioningStatus.Provisioned, organizationId, false));

        var result = await Handler().Handle(new SetUpOrganizationCommand(IdpToken, ClientId, null, organizationId), CancellationToken.None);

        result.Value.OrganizationId.Should().Be(organizationId);
        var request = requests.Should().ContainSingle().Subject;
        request.ExistingOrganizationId.Should().Be(organizationId);
        request.NewOrganization.Should().BeNull();
        request.UserId.Should().Be(_user.Id);
        _publisher.Verify(p => p.Publish(
            It.Is<OrganizationProvisionedForApplicationEvent>(e => !e.OrganizationCreated), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UseExisting_SomeoneElsesOrganization_ReadsAsNotFound()
    {
        var organizationId = Guid.NewGuid();
        ProvisionAnswers(new OrganizationProvisioningOutcome(OrganizationProvisioningStatus.OrganizationNotEligible));

        var result = await Handler().Handle(new SetUpOrganizationCommand(IdpToken, ClientId, null, organizationId), CancellationToken.None);

        result.FirstError.Code.Should().Be("Organization.NotFound");
        result.FirstError.Type.Should().Be(ErrorOr.ErrorType.NotFound);
        _calls.Should().NotContain("publish");
    }

    [Fact]
    public async Task ScreenState_ReportsTheLimit_AndTheOrganizationsThatCouldBeSetUp()
    {
        var owned = Guid.NewGuid();
        _settings.MaxSelfServiceOrganizationsPerUser = 1;
        _organizations.Setup(r => r.CountSelfServiceOwnedAsync(_user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(1);
        _organizations
            .Setup(r => r.GetOrganizationSetupCandidatesAsync(_user.Id, _application.Id, _creatorRoleId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new OrganizationSetupCandidate(owned, "مؤسسة قائمة")]);

        var result = await QueryHandler().Handle(new GetOrganizationSetupQuery(IdpToken, ClientId), CancellationToken.None);

        var state = result.Value.State!;
        state.CanCreate.Should().BeFalse("one owned self-service organization at a limit of one");
        state.Limit.Should().Be(1);
        state.OwnedOrganizations.Should().ContainSingle().Which.Should().Be(new OrganizationSetupOption(owned, "مؤسسة قائمة"));
        state.Email.Should().Be(_user.Email.Value, "the page names the account the session belongs to");
        state.EmailConfirmed.Should().BeTrue();

        // Evidence for the PR: the body the accounts page receives.
        var json = JsonSerializer.Serialize(state, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        json.Should().Contain("\"canCreate\":false").And.Contain("\"limit\":1").And.Contain("\"ownedOrganizations\":[{\"id\":");
    }

    [Fact]
    public async Task ScreenState_ForAnUnprovenAddress_OffersNothingButSaysWhy()
    {
        // Not a refusal: the page needs the address to send the user to confirm
        // it, and an error would leave them on a page with nothing to act on.
        SignIn(TestHelpers.CreateUser(emailConfirmed: false));

        var result = await QueryHandler().Handle(new GetOrganizationSetupQuery(IdpToken, ClientId), CancellationToken.None);

        var state = result.Value.State!;
        state.EmailConfirmed.Should().BeFalse();
        state.CanCreate.Should().BeFalse();
        state.OwnedOrganizations.Should().BeEmpty();
        state.Email.Should().Be(_user.Email.Value);
        _organizations.Verify(
            r => r.GetOrganizationSetupCandidatesAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ScreenState_WithoutASession_IsSignIn()
    {
        var result = await QueryHandler().Handle(new GetOrganizationSetupQuery(null, ClientId), CancellationToken.None);

        result.Value.SignInRequired.Should().BeTrue();
        _organizations.Verify(
            r => r.CountSelfServiceOwnedAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ScreenState_BelowTheLimit_CanCreate()
    {
        _settings.MaxSelfServiceOrganizationsPerUser = 1;
        _organizations.Setup(r => r.CountSelfServiceOwnedAsync(_user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(0);
        _organizations
            .Setup(r => r.GetOrganizationSetupCandidatesAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var result = await QueryHandler().Handle(new GetOrganizationSetupQuery(IdpToken, ClientId), CancellationToken.None);

        result.Value.State!.CanCreate.Should().BeTrue();
        result.Value.State.OwnedOrganizations.Should().BeEmpty();
    }

    [Fact]
    public void TheValidator_RequiresANameOnlyWhenCreating()
    {
        var validator = new SetUpOrganizationCommandValidator();

        validator.Validate(new SetUpOrganizationCommand(IdpToken, ClientId, " ", null)).Errors
            .Should().ContainSingle().Which.ErrorCode.Should().Be("Organization.NameRequired");
        validator.Validate(new SetUpOrganizationCommand(IdpToken, ClientId, new string('x', 201), null)).Errors
            .Should().ContainSingle().Which.ErrorCode.Should().Be("Organization.NameTooLong");
        validator.Validate(new SetUpOrganizationCommand(IdpToken, ClientId, null, Guid.NewGuid())).IsValid
            .Should().BeTrue();
    }

    #region OI-150: the organization step obeys the rules of the request it serves

    private static readonly string Handle = new('a', 64);
    private static readonly string UnknownHandle = new('b', 64);
    private readonly Mock<IAuthorizationRequestRepository> _authorizationRequests = new();
    private readonly IdentityProviderSettings _idpSettings = new();
    private readonly AdjustableTimeProvider _clock = new();

    /// <summary>
    /// The request the page serves, stored by authorize under <see cref="Handle"/>
    /// with <paramref name="prompt"/> <paramref name="storedAgo"/> ago (by default a
    /// minute before the sign-in), and the sign-in answering it,
    /// <paramref name="signedInAgo"/> ago.
    /// </summary>
    /// <param name="lifetime">The stored request's lifetime; 60 minutes by default.</param>
    /// <param name="maxAge">The stored request's <c>max_age</c>, in seconds; none by default.</param>
    private void SetupStoredRequest(
        string? prompt,
        TimeSpan signedInAgo,
        TimeSpan? storedAgo = null,
        string clientId = ClientId,
        TimeSpan? lifetime = null,
        int? maxAge = null)
    {
        _clock.Advance(TimeSpan.Zero);
        var now = _clock.UtcNow;
        var signedInAt = now - signedInAgo;
        var storedAt = now - (storedAgo ?? signedInAgo + TimeSpan.FromMinutes(1));
        _idpSessions
            .Setup(r => r.GetByTokenHashAsync(FakeCredentialHasher.CandidatesOf("idp-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IdpSession(
                Guid.NewGuid(), _user.Id, "idp-hash", signedInAt, signedInAt.AddDays(7), null, null, null));
        _keys.Map(Handle, "handle-hash");
        _authorizationRequests
            .Setup(r => r.GetLiveByHandleHashAsync(FakeCredentialHasher.CandidatesOf("handle-hash"), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AuthorizationRequest.Create(
                "handle-hash", _application.Id, clientId, "code", "https://app.example.com/callback",
                new string('c', 43), "S256", "xyz", prompt, maxAge, "openid", createOrganization: true,
                lifetime ?? TimeSpan.FromMinutes(60), storedAt));

        // A well-formed handle the store does not know, said explicitly rather
        // than left to the mock's default.
        _keys.Map(UnknownHandle, "unknown-hash");
        _authorizationRequests
            .Setup(r => r.GetLiveByHandleHashAsync(FakeCredentialHasher.CandidatesOf("unknown-hash"), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AuthorizationRequest?)null);
    }

    private void SetupScreenState()
    {
        _organizations.Setup(r => r.CountSelfServiceOwnedAsync(_user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(0);
        _organizations
            .Setup(r => r.GetOrganizationSetupCandidatesAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new OrganizationSetupCandidate(Guid.NewGuid(), "مؤسسة قائمة")]);
    }

    private static SetUpOrganizationCommand CreateFor(string? handle) =>
        new(IdpToken, ClientId, "مؤسسة تجريبية", null, handle);

    private List<OrganizationProvisioningRequest> ProvisionWouldSucceed() =>
        ProvisionAnswers(new OrganizationProvisioningOutcome(OrganizationProvisioningStatus.Provisioned, Guid.NewGuid(), true));

    /// <summary>
    /// Both endpoints refuse: the state lists nothing, and the step writes and
    /// publishes nothing.
    /// </summary>
    private async Task AssertBothRefuseAsync(string? handle)
    {
        SetupScreenState();
        var state = await QueryHandler().Handle(
            new GetOrganizationSetupQuery(IdpToken, ClientId, handle), CancellationToken.None);
        state.Value.SignInRequired.Should().BeTrue();
        state.Value.State.Should().BeNull("the person's organizations are not listed to whoever is at the keyboard");

        ProvisionWouldSucceed();
        var step = await Handler().Handle(CreateFor(handle), CancellationToken.None);
        step.IsError.Should().BeFalse();
        step.Value.SignInRequired.Should().BeTrue();
        VerifyNothingWritten();
        _publisher.Verify(
            p => p.Publish(It.IsAny<OrganizationProvisionedForApplicationEvent>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>Both endpoints answer as they always have.</summary>
    private async Task AssertBothAnswerAsync(string? handle)
    {
        SetupScreenState();
        var state = await QueryHandler().Handle(
            new GetOrganizationSetupQuery(IdpToken, ClientId, handle), CancellationToken.None);
        state.Value.SignInRequired.Should().BeFalse();
        state.Value.State!.OwnedOrganizations.Should().ContainSingle();

        var requests = ProvisionWouldSucceed();
        var step = await Handler().Handle(CreateFor(handle), CancellationToken.None);
        step.Value.SignInRequired.Should().BeFalse();
        requests.Should().ContainSingle();
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(6, false)]
    public async Task Step_ForARequestThatDemandedSignIn_CreatesOnlyInsideTheFinishWindow(int minutesSinceSignIn, bool inside)
    {
        SetupStoredRequest("login create", TimeSpan.FromMinutes(minutesSinceSignIn));
        var requests = ProvisionWouldSucceed();

        var result = await Handler().Handle(CreateFor(Handle), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.SignInRequired.Should().Be(!inside);
        if (inside)
        {
            requests.Should().ContainSingle();
        }
        else
        {
            VerifyNothingWritten();
            _publisher.Verify(
                p => p.Publish(It.IsAny<OrganizationProvisionedForApplicationEvent>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(6, false)]
    public async Task ScreenState_ForARequestThatDemandedSignIn_ListsOnlyInsideTheFinishWindow(int minutesSinceSignIn, bool inside)
    {
        SetupStoredRequest("login", TimeSpan.FromMinutes(minutesSinceSignIn));
        SetupScreenState();

        var result = await QueryHandler().Handle(
            new GetOrganizationSetupQuery(IdpToken, ClientId, Handle), CancellationToken.None);

        result.Value.SignInRequired.Should().Be(!inside);
        if (inside)
        {
            result.Value.State!.OwnedOrganizations.Should().ContainSingle();
        }
        else
        {
            result.Value.State.Should().BeNull("the person's organizations are not listed to whoever is at the keyboard");
        }
    }

    [Fact]
    public async Task ForARequestThatDemandedSignIn_ASignInBeforeTheRequestWasStored_DoesNotAnswer()
    {
        // The evidence rule authorize applies: the request was stored a minute
        // ago (when it demanded a fresh sign-in), and the session was minted a
        // minute before that. It is inside the window, but it is not an answer.
        SetupStoredRequest("login create", signedInAgo: TimeSpan.FromMinutes(2), storedAgo: TimeSpan.FromMinutes(1));

        await AssertBothRefuseAsync(Handle);
    }

    [Fact]
    public async Task ForARequestThatDemandedSignIn_ASignInAfterTheRequestWasStored_Answers()
    {
        // Stored two minutes ago, signed in thirty seconds after that.
        SetupStoredRequest("login create", signedInAgo: TimeSpan.FromSeconds(90), storedAgo: TimeSpan.FromMinutes(2));

        await AssertBothAnswerAsync(Handle);
    }

    /// <summary>
    /// A well-formed handle that names no live request of this application. The
    /// request it named can no longer be resumed, so asking to sign in costs the
    /// person nothing, and nothing is listed or created for whoever is at the
    /// keyboard.
    /// </summary>
    public static TheoryData<string, int> RefusedHandles => new()
    {
        { "unknown handle", 6 }, { "unknown handle", 1 },
        { "expired request", 6 }, { "expired request", 1 },
        { "another application's request", 6 }, { "another application's request", 1 },
    };

    [Fact]
    public void RefusedHandles_AreNotEmpty() => RefusedHandles.Count.Should().BeGreaterThan(0);

    [Theory]
    [MemberData(nameof(RefusedHandles))]
    public async Task AWellFormedHandleWithNoLiveRequestOfThisApplication_AnswersNothing(string name, int minutesSinceSignIn)
    {
        var signedInAgo = TimeSpan.FromMinutes(minutesSinceSignIn);
        string handle;
        switch (name)
        {
            case "unknown handle":
                SetupStoredRequest("login", signedInAgo);
                handle = UnknownHandle;
                break;
            case "expired request":
                // Stored 61 minutes ago with the default 60-minute lifetime. The
                // store would not return it; this one does, so the step's own
                // check is what refuses.
                SetupStoredRequest("login", signedInAgo, storedAgo: TimeSpan.FromMinutes(61));
                handle = Handle;
                break;
            case "another application's request":
                SetupStoredRequest("login", signedInAgo, clientId: "OTHER");
                handle = Handle;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(name), name, null);
        }

        await AssertBothRefuseAsync(handle);
    }

    /// <summary>
    /// No usable handle, or a request that never demanded a fresh sign-in: the
    /// step answers as it always has, whatever the age of the sign-in.
    /// </summary>
    public static TheoryData<string> AsBefore => new() { "no handle", "malformed handle", "a request without login" };

    [Fact]
    public void AsBefore_IsNotEmpty() => AsBefore.Count.Should().BeGreaterThan(0);

    [Theory]
    [MemberData(nameof(AsBefore))]
    public async Task WithoutAUsableHandle_OrWithoutLogin_BothAnswerAsBefore(string name)
    {
        // A sign-in six minutes old: outside the window, so only the absence of
        // a usable handle, or of login, lets the step answer.
        SetupStoredRequest(name == "a request without login" ? "create" : "login", TimeSpan.FromMinutes(6));
        var handle = name switch
        {
            "no handle" => null,
            "malformed handle" => Handle.ToUpperInvariant(),
            "a request without login" => Handle,
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null)
        };

        await AssertBothAnswerAsync(handle);
    }

    [Theory]
    [InlineData("AAAA")]
    [InlineData("trailing newline")]
    public async Task AMalformedHandle_NeverReachesTheStore(string shape)
    {
        SetupStoredRequest("login", TimeSpan.FromMinutes(6));
        SetupScreenState();
        var malformed = shape == "trailing newline" ? Handle + "\n" : shape;

        await QueryHandler().Handle(
            new GetOrganizationSetupQuery(IdpToken, ClientId, malformed), CancellationToken.None);

        _authorizationRequests.Verify(
            r => r.GetLiveByHandleHashAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    #endregion

    #region OI-154: a session gone idle answers nothing

    /// <summary>A browser session signed in 31 minutes ago and unused since.</summary>
    private Guid SignInIdle()
    {
        var session = new IdpSession(
            Guid.NewGuid(), _user.Id, "idp-hash", DateTime.UtcNow.AddMinutes(-31), DateTime.UtcNow.AddHours(9), null, null, null);
        _idpSessions.Setup(r => r.GetByTokenHashAsync(FakeCredentialHasher.CandidatesOf("idp-hash"), It.IsAny<CancellationToken>())).ReturnsAsync(session);
        return session.Id;
    }

    private void VerifyNoIdpSessionWrite()
    {
        _idpSessions.Verify(r => r.UpdateAsync(It.IsAny<IdpSession>(), It.IsAny<CancellationToken>()), Times.Never);
        _idpSessions.Verify(
            r => r.RecordActivityAsync(It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Step_WithASessionGoneIdle_IsSignIn_CreatesNothing_AndEndsTheSession()
    {
        var id = SignInIdle();

        var result = await Handler().Handle(Create(), CancellationToken.None);

        result.Value.SignInRequired.Should().BeTrue();
        VerifyNothingWritten();
        _idpSessions.Verify(
            r => r.UpdateAsync(It.Is<IdpSession>(s => s.Id == id && s.IsRevoked), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ScreenState_WithASessionGoneIdle_IsSignIn_AndWritesNothing()
    {
        SignInIdle();

        var result = await QueryHandler().Handle(new GetOrganizationSetupQuery(IdpToken, ClientId), CancellationToken.None);

        result.Value.SignInRequired.Should().BeTrue();
        VerifyNoIdpSessionWrite();
    }

    [Fact]
    public async Task TheStep_RecordsAUseOfTheSession_TheScreenStateDoesNot()
    {
        _organizations
            .Setup(r => r.GetOrganizationSetupCandidatesAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        await QueryHandler().Handle(new GetOrganizationSetupQuery(IdpToken, ClientId), CancellationToken.None);
        VerifyNoIdpSessionWrite();

        ProvisionAnswers(new OrganizationProvisioningOutcome(OrganizationProvisioningStatus.Provisioned, Guid.NewGuid(), true));
        await Handler().Handle(Create(), CancellationToken.None);

        _idpSessions.Verify(
            r => r.RecordActivityAsync(It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private void VerifyUsesRecorded(int times) =>
        _idpSessions.Verify(
            r => r.RecordActivityAsync(It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
            Times.Exactly(times));

    [Fact]
    public async Task TheStep_RefusedByTheRequestCheck_RecordsNoUse()
    {
        // OI-154 review F6: another application's handle. A refused step keeps
        // nothing alive, as a refused authorize keeps nothing alive.
        SetupStoredRequest("login", TimeSpan.FromMinutes(1), clientId: "OTHER");

        var result = await Handler().Handle(CreateFor(Handle), CancellationToken.None);

        result.Value.SignInRequired.Should().BeTrue();
        VerifyUsesRecorded(0);
    }

    [Fact]
    public async Task TheStep_RefusedForAnUnconfirmedEmail_RecordsNoUse()
    {
        SignIn(TestHelpers.CreateUser(emailConfirmed: false));

        var result = await Handler().Handle(Create(), CancellationToken.None);

        result.IsError.Should().BeTrue();
        VerifyUsesRecorded(0);
    }

    [Fact]
    public async Task TheStep_ThatRuns_RecordsOneUse()
    {
        ProvisionWouldSucceed();

        var result = await Handler().Handle(Create(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.SignInRequired.Should().BeFalse();
        VerifyUsesRecorded(1);
    }

    [Fact]
    public async Task TheStep_WhoseSessionEndedSinceTheRead_IsSignIn_AndCreatesNothing()
    {
        // The write re-checks the session; refused, it ended meanwhile (a sign-out
        // in another tab): no session. Set after the handler, whose reader records
        // every use by default.
        var handler = Handler();
        _idpSessions
            .Setup(r => r.RecordActivityAsync(It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var result = await handler.Handle(Create(), CancellationToken.None);

        result.Value.SignInRequired.Should().BeTrue();
        VerifyNothingWritten();
    }

    #endregion

    #region OI-301: the application's demands on the session, before anything about the person

    private readonly Mock<IApplicationMfaPolicy> _mfaPolicy = new();
    private readonly CapturingLogger<OrganizationSetupSession> _sessionLog = new();
    private readonly CapturingLogger<SetUpOrganizationCommandHandler> _stepLog = new();
    private readonly SignInAllowanceSpy _signInAllowance = new();

    private void Enforce() =>
        _idpSettings.ApplicationMfaEnforcement = nameof(ApplicationMfaEnforcementMode.Enforce);

    /// <summary>The policy finds the session short of the application's second step, whatever it is asked.</summary>
    private void SessionShortOfTheSecondStep() =>
        _mfaPolicy
            .Setup(p => p.EvaluateAsync(It.IsAny<bool>(), It.IsAny<Guid>(), It.IsAny<AuthenticationMethods>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApplicationMfaRequirement.StepUp);

    /// <summary>A sign-in <paramref name="signedInAgo"/> ago, by the frozen clock.</summary>
    private void SignInAged(TimeSpan signedInAgo, AuthenticationMethods? methods = null, bool persistent = false)
    {
        _clock.Advance(TimeSpan.Zero);
        var signedInAt = _clock.UtcNow - signedInAgo;
        _idpSessions
            .Setup(r => r.GetByTokenHashAsync(FakeCredentialHasher.CandidatesOf("idp-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IdpSession(
                Guid.NewGuid(), _user.Id, "idp-hash", signedInAt, signedInAt.AddDays(7), null, null, null,
                isPersistent: persistent, authMethods: methods?.ToStored()));
    }

    /// <summary>
    /// Both endpoints refuse (<see cref="AssertBothRefuseAsync"/>), and nothing about the person was
    /// read past the session: no count, no organization, no use of the session.
    /// </summary>
    private async Task AssertTheDemandsRefuseAsync(string? handle)
    {
        await AssertBothRefuseAsync(handle);
        _organizations.Verify(
            r => r.CountSelfServiceOwnedAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _organizations.Verify(
            r => r.GetOrganizationSetupCandidatesAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
        VerifyUsesRecorded(0);
    }

    private void VerifyPublishedOnce() =>
        _publisher.Verify(
            p => p.Publish(It.IsAny<OrganizationProvisionedForApplicationEvent>(), It.IsAny<CancellationToken>()),
            Times.Once);

    /// <summary>Every line the step's two loggers wrote, the shared session check's included.</summary>
    private List<CapturedLogEntry> StepLines() => [.. _sessionLog.Entries, .. _stepLog.Entries];

    /// <summary>
    /// No line of the step carries an <c>app-mfa.</c> signal: authorize wrote its own for this
    /// sign-in, and the operator's counts must not see a second.
    /// </summary>
    private void VerifyNoAppMfaSignal(List<CapturedLogEntry> lines) =>
        lines.Should().NotContain(
            line => line.Message.Contains("app-mfa.") || line.Values.Any(value => value.Contains("app-mfa.")));

    public static TheoryData<string> HandleShapes => new() { "no handle", "malformed handle", "live handle" };

    [Fact]
    public void HandleShapes_AreNotEmpty() => HandleShapes.Count.Should().BeGreaterThan(0);

    [Theory]
    [MemberData(nameof(HandleShapes))]
    public async Task UnderEnforce_ASessionShortOfTheApplicationsSecondStep_IsSignIn_WithEveryHandleShape(string shape)
    {
        // A stolen one-factor cookie: the handle leniency is about which request the page
        // serves, not about the session's strength.
        Enforce();
        SetupStoredRequest("create", TimeSpan.FromMinutes(1));
        var handle = shape switch
        {
            "no handle" => null,
            "malformed handle" => Handle.ToUpperInvariant(),
            "live handle" => Handle,
            _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, null)
        };
        SessionShortOfTheSecondStep();

        await AssertTheDemandsRefuseAsync(handle);

        var lines = StepLines();
        lines.Count(line => line.Message.Contains("two-step requirement")).Should().Be(2, "one plain line per refusal, at each endpoint");
        VerifyNoAppMfaSignal(lines);
    }

    [Theory]
    [InlineData("Monitor")]
    [InlineData("1")]
    public async Task NotUnderEnforce_ASessionShortOfTheSecondStep_BothAnswerAsBefore_AndLogNoSignal(string setting)
    {
        // "1" is no recognised value, so it reads as Monitor: authorize lets the session
        // through, and so does the step.
        _idpSettings.ApplicationMfaEnforcement = setting;
        SessionShortOfTheSecondStep();

        await AssertBothAnswerAsync(handle: null);

        VerifyPublishedOnce();
        var lines = StepLines();
        lines.Should().NotBeEmpty("the step logs what it provisioned, so the checks below read real lines");
        VerifyNoAppMfaSignal(lines);
        lines.Should().NotContain(
            line => line.Message.Contains("two-step requirement"), "under Monitor the step logs nothing new");
    }

    [Fact]
    public async Task UnderEnforce_ASessionThatMetTheSecondStep_BothAnswer()
    {
        Enforce();
        _mfaPolicy
            .Setup(p => p.EvaluateAsync(It.IsAny<bool>(), It.IsAny<Guid>(), It.IsAny<AuthenticationMethods>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApplicationMfaRequirement.None);

        await AssertBothAnswerAsync(handle: null);

        VerifyPublishedOnce();
    }

    [Fact]
    public async Task UnderEnforce_ThePolicyIsAskedAboutThisApplication_ThisPerson_AndThisSession()
    {
        Enforce();
        var application = new Auth.Domain.Entities.Application(
            _application.Id, ClientId, "Shop", null, "https://shop.example.com", null, null,
            isActive: true, allowSelfRegistration: false, requireTwoFactor: true,
            requireEmailVerification: false, sessionTimeoutMinutes: 60, maxConcurrentSessions: 5,
            DateTime.UtcNow, Guid.NewGuid(), null, null, ApplicationAccessMode.Everyone);
        application.LoadOrganizationCreation(true, _creatorRoleId);
        _applications.Setup(r => r.GetByCodeAsync(ClientId, It.IsAny<CancellationToken>())).ReturnsAsync(application);
        var methods = AuthenticationMethods.Password.With(AuthenticationMethods.Totp);
        SignInAged(TimeSpan.FromMinutes(1), methods);

        // Any other question is answered "short", so only the right one lets both endpoints answer.
        SessionShortOfTheSecondStep();
        _mfaPolicy
            .Setup(p => p.EvaluateAsync(
                true, _user.Id, It.Is<AuthenticationMethods>(m => m.Value == methods.Value), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApplicationMfaRequirement.None);

        await AssertBothAnswerAsync(handle: null);

        _mfaPolicy.Verify(
            p => p.EvaluateAsync(
                true, _user.Id, It.Is<AuthenticationMethods>(m => m.Value == methods.Value), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    [Theory]
    [InlineData(11, false)]
    [InlineData(9, true)]
    public async Task WithATenMinuteWindow_OnlyASignInWithinIt_IsAnswered(int minutesSinceSignIn, bool answered)
    {
        _application.LoadReauthenticationMaxAge(10);
        SignInAged(TimeSpan.FromMinutes(minutesSinceSignIn));

        if (answered)
        {
            await AssertBothAnswerAsync(handle: null);
            return;
        }

        await AssertTheDemandsRefuseAsync(handle: null);
        StepLines().Count(line => line.Message.Contains("re-authentication window"))
            .Should().Be(2, "one plain line per refusal, at each endpoint");
    }

    [Fact]
    public async Task WithoutAWindow_ASignInThreeDaysOld_IsAnswered()
    {
        // Persistent, so the browser session's idle limit plays no part.
        SignInAged(TimeSpan.FromDays(3), persistent: true);

        await AssertBothAnswerAsync(handle: null);
    }

    [Fact]
    public async Task TheRequestsMaxAge_IsNotApplied()
    {
        // Whoever starts the request chooses max_age; authorize applies it again on the
        // resume, before any code.
        SetupStoredRequest("create", TimeSpan.FromMinutes(5), maxAge: 60);

        await AssertBothAnswerAsync(Handle);
    }

    [Fact]
    public async Task UnderEnforce_AShortSessionWithAnUnprovenEmail_IsSignIn_AndTheEmailIsNotTold()
    {
        Enforce();
        SessionShortOfTheSecondStep();
        SignIn(TestHelpers.CreateUser(emailConfirmed: false));

        var state = await QueryHandler().Handle(new GetOrganizationSetupQuery(IdpToken, ClientId), CancellationToken.None);
        state.IsError.Should().BeFalse();
        state.Value.SignInRequired.Should().BeTrue();
        state.Value.State.Should().BeNull("neither the email nor the unconfirmed shape is told to this session");

        var step = await Handler().Handle(Create(), CancellationToken.None);
        step.IsError.Should().BeFalse("the demands come before User.EmailNotConfirmed");
        step.Value.SignInRequired.Should().BeTrue();
        VerifyNothingWritten();
        VerifyUsesRecorded(0);
    }

    [Fact]
    public async Task UnderEnforce_AShortSession_ForAnApplicationNotOffering_IsCreationFromApplicationUnavailable()
    {
        // A fact about the application, which authorize tells before anyone signs in.
        Enforce();
        SessionShortOfTheSecondStep();
        _application.LoadOrganizationCreation(false, _creatorRoleId);

        var state = await QueryHandler().Handle(new GetOrganizationSetupQuery(IdpToken, ClientId), CancellationToken.None);
        state.IsError.Should().BeTrue();
        state.FirstError.Code.Should().Be("Organization.CreationFromApplicationUnavailable");

        var step = await Handler().Handle(Create(), CancellationToken.None);
        step.IsError.Should().BeTrue();
        step.FirstError.Code.Should().Be("Organization.CreationFromApplicationUnavailable");
        VerifyNothingWritten();
    }

    #endregion

    // --- OI-326 B1: the sign-in allowance ---

    [Fact]
    public async Task SetUp_MarksTheSuccess()
    {
        ProvisionAnswers(new OrganizationProvisioningOutcome(OrganizationProvisioningStatus.Provisioned, Guid.NewGuid(), true));

        (await Handler().Handle(Create(), CancellationToken.None)).IsError.Should().BeFalse();

        _signInAllowance.SecretsAccepted.Should().Be(1);
        _signInAllowance.AccountsNamed.Should().ContainSingle("it names the person its single sign-on session proved");
    }

    [Fact]
    public async Task AlreadySetUp_MarksNothing_SoTheSameSessionCannotRepeatItWithoutLimit()
    {
        ProvisionAnswers(new OrganizationProvisioningOutcome(OrganizationProvisioningStatus.AlreadySetUp, Guid.NewGuid(), false));

        (await Handler().Handle(Create(), CancellationToken.None)).IsError.Should().BeFalse();

        _signInAllowance.SecretsAccepted.Should().Be(0, "only the setting up gives the place back");
    }

    [Fact]
    public async Task AtTheLimit_MarksNothing()
    {
        ProvisionAnswers(new OrganizationProvisioningOutcome(OrganizationProvisioningStatus.LimitReached));

        (await Handler().Handle(Create(), CancellationToken.None)).IsError.Should().BeTrue();

        _signInAllowance.SecretsAccepted.Should().Be(0);
    }
}
