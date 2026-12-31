using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Authorize;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Modules.Authentication.Controllers;
using Auth_API.Tests.Helpers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Auth.Domain.ValueObjects;

namespace Auth_API.Tests.Authentication.Commands;

/// <summary>
/// OI-145: the accounts pages carry <c>client_id</c> and a 64-hex handle to a
/// stored authorize request, never the authorize URL itself, which a web
/// application firewall refuses as a remote file inclusion. The handler runs with
/// the shipped settings (handles on, D-145-1 (b)) and an in-memory store, so a
/// request stored by one call is the one the next call resumes.
/// </summary>
public class AuthorizationRequestHandleTests
{
    private const string ClientId = "CRM";
    private const string OtherClientId = "OTHER";
    private const string RedirectUri = "https://app.example.com/callback";
    private const string Accounts = "https://accounts.example.com";
    private const string OriginalUrl = "https://auth.example.com/api/v1/auth/authorize?response_type=code&client_id=CRM";
    private static readonly string ValidChallenge = new('a', 43);
    private static readonly Regex HexHandle = new("^[0-9a-f]{64}$");

    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IApplicationAccessRepository> _access = new();
    private readonly Mock<IIdpSessionRepository> _sessions = new();
    private readonly Mock<IAuthorizationCodeRepository> _codes = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IJwtTokenService> _tokens = new();
    private readonly FakeCredentialHasher _keys = new();
    private readonly Mock<IOrganizationRepository> _organizations = new();
    private readonly Mock<IRoleRepository> _roles = new();
    private readonly Mock<IPermissionRepository> _permissions = new();
    private readonly InMemoryAuthorizationRequests _store = new();
    private readonly List<AuthorizationCode> _issued = [];
    private readonly List<string> _generated = [];
    private readonly CapturingLogger<AuthorizeCommandHandler> _logger = new();
    private readonly IStepUpTicketService _stepUp;

    // The system time unless a test walks a timeline (OI-150).
    private readonly AdjustableTimeProvider _clock = new();

    // The shipped defaults: nothing here turns the switch on.
    private readonly IdentityProviderSettings _settings = new() { AccountsBaseUrl = Accounts };

    // R1 and the code budget (OI-326 PR E): room everywhere unless a test says otherwise.
    private readonly TestAuthorizationRequestLimits _limits = new();

    // The two switches of every application set up here (OI-348): the panel, and the platform's logo without it.
    private (bool PanelShown, bool LogoShown) _panel = (true, true);

    private readonly AuthorizeCommandHandler _handler;

    public AuthorizationRequestHandleTests()
    {
        _access
            .Setup(r => r.IsUserEntitledAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _keys.MapAll(value => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"hash:{value}")));
        // The real generator's shape since OI-142: 32 random bytes as lowercase hex.
        _tokens
            .Setup(s => s.GenerateRefreshToken())
            .Returns(() =>
            {
                var value = RandomNumberGenerator.GetHexString(64, lowercase: true);
                _generated.Add(value);
                return value;
            });
        _codes
            .Setup(r => r.CreateAsync(It.IsAny<AuthorizationCode>(), It.IsAny<CancellationToken>()))
            .Callback<AuthorizationCode, CancellationToken>((code, _) => _issued.Add(code))
            .ReturnsAsync((AuthorizationCode code, CancellationToken _) => code);

        _stepUp = new Auth.Infrastructure.Authentication.StepUpTicketService(_keys);

        _handler = new AuthorizeCommandHandler(
            _applications.Object,
            _access.Object,
            TestIdpSessions.Reader(_sessions, _keys, _settings, _clock),
            _codes.Object,
            _store,
            _users.Object,
            _tokens.Object,
            _keys,
            _stepUp,
            TestAppMfa.Tickets(),
            TestAppMfa.Policy(),
            _organizations.Object,
            new Auth.Application.Common.OrganizationCreatorRoleCheck(new Auth.Application.Common.ApplicationRoleUsabilityCheck(_roles.Object, _permissions.Object)),
            TestDelegationConsent.NotRequired(),
            _limits, TestHelpers.CreateOptions(_settings),
            _clock,
            _logger);
    }

    #region Arrangement

    private static AuthorizeCommand Command(
        string? prompt = null,
        string? maxAge = null,
        string? scope = null,
        string? createOrganization = null,
        string? state = "xyz",
        string? idpSessionToken = null,
        string? stepUpTicket = null,
        string? uiLocales = null,
        string? uiTheme = null) => new(
            "code",
            ClientId,
            RedirectUri,
            ValidChallenge,
            "S256",
            state,
            idpSessionToken,
            OriginalUrl,
            "127.0.0.1",
            prompt,
            maxAge,
            stepUpTicket,
            scope,
            createOrganization,
            UiLocales: uiLocales,
            UiTheme: uiTheme);

    private ResumeAuthorizationCommand Resume(
        string? handle,
        string? clientId = ClientId,
        bool skipOrganization = false,
        string? idpSessionToken = null,
        string? stepUpTicket = null) =>
        new(clientId, handle, skipOrganization, idpSessionToken, stepUpTicket, "127.0.0.1");

    private Auth.Domain.Entities.Application SetupApplication(
        string code = ClientId, bool isActive = true, string? allowedScopes = "profile email")
    {
        var application = TestHelpers.CreateApplication(code: code, isActive: isActive);
        application.LoadRedirectUris([RedirectUri]);
        application.LoadAllowedScopes(allowedScopes);
        application.LoadLoginPanel(_panel.PanelShown, _panel.LogoShown);

        _applications
            .Setup(r => r.GetByCodeAsync(code, It.IsAny<CancellationToken>()))
            .ReturnsAsync(application);

        return application;
    }

    /// <summary>A valid session <paramref name="age"/> old; returns its cookie value.</summary>
    private (string Token, Guid UserId) SetupSession(TimeSpan age = default)
    {
        var userId = Guid.NewGuid();
        var createdAt = _clock.UtcNow - age;
        var session = new IdpSession(
            Guid.NewGuid(), userId, "idp-hash", createdAt, createdAt.AddDays(7), null, null, null);

        _keys.Map("idp-token", "idp-hash");
        _sessions
            .Setup(r => r.GetByTokenHashAsync(FakeCredentialHasher.CandidatesOf("idp-hash"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(session);
        _users
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateUser(id: userId));

        return ("idp-token", userId);
    }

    private void SetupCreatorRole(Auth.Domain.Entities.Application application)
    {
        var roleId = Guid.NewGuid();
        application.LoadOrganizationCreation(true, roleId);
        _roles
            .Setup(r => r.GetByIdAsync(roleId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateRole(id: roleId, applicationId: application.Id, isActive: true));
        _permissions
            .Setup(r => r.GetRolePermissionsAsync(roleId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([TestHelpers.CreatePermission(code: "crm:perm0")]);
    }

    private void SetupOrganization(Guid userId, Guid? organizationId) =>
        _organizations
            .Setup(r => r.FindOrganizationSetUpForApplicationAsync(
                userId, It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(organizationId);

    private string Hash(string value) => _keys.Of(value);

    /// <summary>A stored request for <see cref="ClientId"/> under <paramref name="handle"/>.</summary>
    private AuthorizationRequest StoreDirectly(
        string handle, Guid applicationId, DateTime createdAt, TimeSpan lifetime)
    {
        var row = AuthorizationRequest.Create(
            Hash(handle), applicationId, ClientId, "code", RedirectUri, ValidChallenge, "S256",
            "xyz", null, null, "openid", createOrganization: false, lifetime, createdAt);
        _store.Rows.Add(row);
        return row;
    }

    private static Dictionary<string, string> QueryOf(string url) =>
        QueryHelpers.ParseQuery(new Uri(url).Query).ToDictionary(pair => pair.Key, pair => pair.Value.ToString());

    private static string HandleIn(string url) => QueryOf(url)["auth_request"];

    /// <summary>
    /// Everything a relying party or a browser can observe about an authorize
    /// answer, with the random code replaced by what it was bound to.
    /// </summary>
    private static object Outcome(AuthorizeResult result, AuthorizationCode? code)
    {
        var uri = new Uri(result.RedirectUrl);
        var query = QueryOf(result.RedirectUrl);

        return new
        {
            Target = uri.GetLeftPart(UriPartial.Path),
            Error = query.GetValueOrDefault("error"),
            State = query.GetValueOrDefault("state"),
            CodeIssued = query.ContainsKey("code"),
            Grant = code is null
                ? null
                : new { code.ApplicationId, code.UserId, code.RedirectUri, code.CodeChallenge, code.Scope },
            result.IsLoginRedirect,
            StepUpDemanded = result.StepUpTicketToSet is not null,
            result.ClearStepUpTicket
        };
    }

    private async Task<(AuthorizeResult Result, AuthorizationCode? Code)> RunAsync(
        Func<Task<ErrorOr.ErrorOr<AuthorizeResult>>> call)
    {
        var before = _issued.Count;
        var result = await call();
        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : "");
        return (result.Value, _issued.Count > before ? _issued[^1] : null);
    }

    #endregion

    #region T1: the accounts redirect carries client_id and a handle, nothing else

    public static TheoryData<string> AccountsPages => new() { "login", "register", "create-organization" };

    [Fact]
    public void AccountsPages_AreNotEmpty() => AccountsPages.Count.Should().BeGreaterThan(0);

    /// <summary>Each accounts page an authorize request can be sent to, reached the way it is reached.</summary>
    private async Task<AuthorizeResult> ReachAsync(string page, string? uiLocales = null, string? uiTheme = null)
    {
        var application = SetupApplication();
        switch (page)
        {
            case "login":
                return (await _handler.Handle(
                    Command(uiLocales: uiLocales, uiTheme: uiTheme), CancellationToken.None)).Value;
            case "register":
                return (await _handler.Handle(
                    Command(prompt: "create", uiLocales: uiLocales, uiTheme: uiTheme), CancellationToken.None)).Value;
            case "create-organization":
                SetupCreatorRole(application);
                var (token, userId) = SetupSession();
                SetupOrganization(userId, null);
                return (await _handler.Handle(
                    Command(createOrganization: "true", idpSessionToken: token, uiLocales: uiLocales, uiTheme: uiTheme),
                    CancellationToken.None)).Value;
            default:
                throw new ArgumentOutOfRangeException(nameof(page), page, null);
        }
    }

    [Theory]
    [MemberData(nameof(AccountsPages))]
    public async Task Authorize_ToAnAccountsPage_CarriesOnlyTheClientIdAndAHandle(string page)
    {
        var result = await ReachAsync(page);

        result.RedirectUrl.Should().StartWith($"{Accounts}/{page}?");
        var query = QueryOf(result.RedirectUrl);
        query.Keys.Should().BeEquivalentTo(["client_id", "auth_request"], "no other parameter rides along");
        query["client_id"].Should().Be(ClientId);
        query["auth_request"].Should().MatchRegex(HexHandle);
        query.Values.Should().NotContain(value => value.Contains("://"),
            "a value holding an off-site address is what the firewall refused");
        new Uri(result.RedirectUrl).Query.Should().NotContainEquivalentOf("%3A%2F%2F");
    }

    [Theory]
    [MemberData(nameof(AccountsPages))]
    public async Task Authorize_ToAnAccountsPage_StoresOneRowUnderTheHashNeverTheHandle(string page)
    {
        var result = await ReachAsync(page);
        var handle = HandleIn(result.RedirectUrl);

        var row = _store.Rows.Should().ContainSingle().Subject;
        row.HandleHash.Should().Be(Hash(handle));
        typeof(AuthorizationRequest).GetProperties()
            .Select(property => property.GetValue(row)?.ToString())
            .Should().NotContain(handle, "only the hash of the handle is stored");
    }

    [Fact]
    public async Task Authorize_StoresTheValidatedValues_NormalisedAndBounded()
    {
        var application = SetupApplication();
        var before = DateTime.UtcNow;

        await _handler.Handle(
            Command(prompt: "  LOGIN consent  ", maxAge: "120", scope: "email  openid offline_access email", state: "s 1/2"),
            CancellationToken.None);

        var row = _store.Rows.Should().ContainSingle().Subject;
        row.ApplicationId.Should().Be(application.Id);
        row.ClientId.Should().Be(ClientId);
        row.ResponseType.Should().Be("code");
        row.RedirectUri.Should().Be(RedirectUri);
        row.CodeChallenge.Should().Be(ValidChallenge);
        row.CodeChallengeMethod.Should().Be("S256");
        row.State.Should().Be("s 1/2", "state is stored verbatim");
        row.Prompt.Should().Be("login", "the recognised values in canonical order; consent is ignored at authorize too");
        row.MaxAge.Should().Be(120);
        row.Scope.Should().Be("openid email", "the canonical requested set");
        row.CreateOrganization.Should().BeFalse();
        row.CreatedAt.Should().BeOnOrAfter(before);
        row.ExpiresAt.Should().BeCloseTo(row.CreatedAt.AddMinutes(60), TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Authorize_MalformedMaxAge_IsStoredAsAbsent_AsAuthorizeIgnoresIt()
    {
        SetupApplication();

        await _handler.Handle(Command(maxAge: "soon"), CancellationToken.None);

        _store.Rows.Should().ContainSingle().Which.MaxAge.Should().BeNull();
    }

    [Theory]
    [InlineData(30, 30)]
    [InlineData(0, 5)]
    [InlineData(100_000, 1440)]
    public async Task Authorize_ExpiryIsTheConfiguredLifetime_HeldToItsRange(int configured, int expected)
    {
        _settings.AuthorizationRequestLifetimeMinutes = configured;
        SetupApplication();

        await _handler.Handle(Command(), CancellationToken.None);

        var row = _store.Rows.Should().ContainSingle().Subject;
        (row.ExpiresAt - row.CreatedAt).Should().Be(TimeSpan.FromMinutes(expected));
    }

    [Fact]
    public async Task Authorize_PromptNone_NeverReachesAnAccountsPage_SoStoresNothing()
    {
        SetupApplication();

        var result = await _handler.Handle(Command(prompt: "none"), CancellationToken.None);

        result.Value.RedirectUrl.Should().Be($"{RedirectUri}?error=login_required&state=xyz");
        _store.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task Authorize_WithACode_StoresNothing()
    {
        SetupApplication();
        var (token, _) = SetupSession();

        var (result, code) = await RunAsync(() => _handler.Handle(Command(idpSessionToken: token), CancellationToken.None));

        result.RedirectUrl.Should().StartWith($"{RedirectUri}?code=");
        code.Should().NotBeNull();
        _store.Rows.Should().BeEmpty("only the two accounts redirects store a request");
    }

    [Fact]
    public async Task Authorize_StoreFails_Throws_AndNeverFallsBackToTheFullUrl()
    {
        SetupApplication();
        _store.FailInsertWith = new InvalidOperationException("database unavailable");

        var act = () => _handler.Handle(Command(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>(
            "a silent fallback to returnTo would hand the browser to the firewall again");
    }

    [Fact]
    public async Task Authorize_StepUpDemand_StillSetsItsCookie_WithTheHandleRedirect()
    {
        SetupApplication();
        var (token, _) = SetupSession();

        var result = await _handler.Handle(Command(prompt: "login", idpSessionToken: token), CancellationToken.None);

        result.Value.RedirectUrl.Should().StartWith($"{Accounts}/login?client_id={ClientId}&auth_request=");
        result.Value.StepUpTicketToSet.Should().NotBeNull();
        result.Value.IsLoginRedirect.Should().BeTrue();
    }

    [Fact]
    public async Task NoLogLine_CarriesTheHandle()
    {
        SetupApplication();
        var first = await _handler.Handle(Command(), CancellationToken.None);
        var handle = HandleIn(first.Value.RedirectUrl);
        await _handler.Handle(Resume(handle), CancellationToken.None);
        await _handler.Handle(Resume(handle, clientId: OtherClientId), CancellationToken.None);

        _logger.Entries.Should().NotBeEmpty();
        _logger.Entries.Should().NotContain(entry =>
            entry.Message.Contains(handle) || entry.Values.Any(value => value.Contains(handle)));
    }

    #endregion

    #region T2: resuming a stored request ends exactly where a direct authorize ends

    /// <summary>
    /// The authorize parameters of <see cref="AuthController.Authorize"/>, each with
    /// a distinctive valid value and the value its stored field must hold.
    /// </summary>
    private static readonly Dictionary<string, (string Sent, Func<AuthorizationRequest, object?> Stored, object? Expected)> StoredFields = new()
    {
        ["response_type"] = ("code", row => row.ResponseType, "code"),
        ["client_id"] = (ClientId, row => row.ClientId, ClientId),
        ["redirect_uri"] = (RedirectUri, row => row.RedirectUri, RedirectUri),
        ["code_challenge"] = (new string('c', 50), row => row.CodeChallenge, new string('c', 50)),
        ["code_challenge_method"] = ("S256", row => row.CodeChallengeMethod, "S256"),
        ["state"] = ("st/9 x", row => row.State, "st/9 x"),
        ["prompt"] = ("create login", row => row.Prompt, "login create"),
        ["max_age"] = ("321", row => row.MaxAge, 321),
        ["scope"] = ("profile openid", row => row.Scope, "openid profile"),
        ["create_organization"] = ("true", row => row.CreateOrganization, true),
        ["ui_locales"] = ("ar-EG fr", row => row.Hints.Language, "ar"),
        ["ui_theme"] = ("dark", row => row.Hints.Theme, "dark"),
        // OI-293 P1: stored only for an application with a resource address, which it must equal.
        ["resource"] = (McpResource, row => row.Resource, McpResource),
    };

    [Fact]
    public async Task EveryAuthorizeQueryParameter_IsStored()
    {
        // Reflection, so a parameter added to the endpoint without a column here
        // fails this test instead of vanishing silently on every resume.
        var parameters = typeof(AuthController).GetMethod(nameof(AuthController.Authorize))!
            .GetParameters()
            .Select(parameter => parameter.GetCustomAttribute<FromQueryAttribute>()?.Name)
            .OfType<string>()
            .ToList();

        parameters.Should().HaveCountGreaterThan(0);
        parameters.Should().BeEquivalentTo(StoredFields.Keys,
            "every authorize parameter needs a stored field, or a resume would drop it");

        var application = SetupApplication();
        application.LoadResourceUri(McpResource);
        SetupCreatorRole(application);
        var sent = StoredFields.ToDictionary(field => field.Key, field => field.Value.Sent);

        var result = await _handler.Handle(
            new AuthorizeCommand(
                sent["response_type"], sent["client_id"], sent["redirect_uri"], sent["code_challenge"],
                sent["code_challenge_method"], sent["state"], IdpSessionToken: null, OriginalUrl, "127.0.0.1",
                sent["prompt"], sent["max_age"], StepUpTicket: null, sent["scope"], sent["create_organization"],
                UiLocales: sent["ui_locales"], UiTheme: sent["ui_theme"], Resource: sent["resource"]),
            CancellationToken.None);

        result.Value.RedirectUrl.Should().StartWith($"{Accounts}/register?");
        var row = _store.Rows.Should().ContainSingle().Subject;
        foreach (var (name, field) in StoredFields)
        {
            field.Stored(row).Should().Be(field.Expected, $"{name} must be stored as authorize read it");
        }

        // And read back: the command a resume runs carries every parameter again,
        // in a form authorize reads to the same decision.
        var resumed = AuthorizeCommandHandler.FromStored(row, Resume(HandleIn(result.Value.RedirectUrl)));
        ResumedFields.Keys.Should().BeEquivalentTo(parameters, "every authorize parameter must be read back on a resume");
        foreach (var (name, field) in ResumedFields)
        {
            field.Read(resumed).Should().Be(field.Expected, $"{name} must reach the resumed request");
        }
    }

    /// <summary>
    /// Each authorize parameter as the resumed command carries it, for the sent
    /// values of <see cref="StoredFields"/>: canonical where authorize reads loosely.
    /// </summary>
    private static readonly Dictionary<string, (Func<AuthorizeCommand, string?> Read, string? Expected)> ResumedFields = new()
    {
        ["response_type"] = (command => command.ResponseType, "code"),
        ["client_id"] = (command => command.ClientId, ClientId),
        ["redirect_uri"] = (command => command.RedirectUri, RedirectUri),
        ["code_challenge"] = (command => command.CodeChallenge, new string('c', 50)),
        ["code_challenge_method"] = (command => command.CodeChallengeMethod, "S256"),
        ["state"] = (command => command.State, "st/9 x"),
        ["prompt"] = (command => command.Prompt, "login create"),
        ["max_age"] = (command => command.MaxAge, "321"),
        ["scope"] = (command => command.Scope, "openid profile"),
        ["create_organization"] = (command => command.CreateOrganization, "true"),
        ["ui_locales"] = (command => command.UiLocales, "ar"),
        ["ui_theme"] = (command => command.UiTheme, "dark"),
        ["resource"] = (command => command.Resource, McpResource),
    };

    public static TheoryData<string> EquivalenceCases => new()
    {
        "code with state and grant",
        "scope dropped",
        "prompt=login, not yet proved",
        "prompt=login, proved",
        "max_age exceeded",
        "max_age met",
        "organization required",
        "organization present",
        "prompt=create without a session",
        "session gone",
    };

    [Fact]
    public void EquivalenceCases_AreNotEmpty() => EquivalenceCases.Count.Should().BeGreaterThan(0);

    [Theory]
    [MemberData(nameof(EquivalenceCases))]
    public async Task Resume_EndsWhereADirectAuthorizeEnds(string name)
    {
        var application = SetupApplication();
        var command = name switch
        {
            "code with state and grant" => Command(scope: "openid profile email", state: "s-1 /x"),
            "scope dropped" => Command(scope: "openid phone email"),
            "prompt=login, not yet proved" or "prompt=login, proved" => Command(prompt: "login"),
            "max_age exceeded" or "max_age met" => Command(maxAge: "60"),
            "organization required" or "organization present" => Command(createOrganization: "true"),
            "prompt=create without a session" => Command(prompt: "create"),
            "session gone" => Command(),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null)
        };
        if (command.CreateOrganization is not null)
        {
            SetupCreatorRole(application);
        }

        // The stored request: what the first, sessionless trip through authorize kept.
        var first = await _handler.Handle(command, CancellationToken.None);
        var handle = HandleIn(first.Value.RedirectUrl);

        // The browser as it comes back from the accounts page.
        string? token = null;
        string? ticket = null;
        switch (name)
        {
            case "prompt=login, not yet proved":
            case "code with state and grant":
            case "scope dropped":
            case "max_age met":
                token = SetupSession().Token;
                break;
            case "prompt=login, proved":
                ticket = _stepUp.Issue(ClientId, ValidChallenge, _clock.UtcNow.AddSeconds(-30));
                token = SetupSession(TimeSpan.FromSeconds(5)).Token;
                break;
            case "max_age exceeded":
                token = SetupSession(TimeSpan.FromMinutes(10)).Token;
                break;
            case "organization required":
            case "organization present":
                (token, var userId) = SetupSession();
                SetupOrganization(userId, name == "organization present" ? Guid.NewGuid() : null);
                break;
        }

        var direct = await RunAsync(() => _handler.Handle(
            command with { IdpSessionToken = token, StepUpTicket = ticket }, CancellationToken.None));
        var resumed = await RunAsync(() => _handler.Handle(
            Resume(handle, idpSessionToken: token, stepUpTicket: ticket), CancellationToken.None));

        Outcome(resumed.Result, resumed.Code).Should().BeEquivalentTo(Outcome(direct.Result, direct.Code));
    }

    [Fact]
    public async Task Resume_IssuesTheCodeForTheStoredRequest_AndKeepsTheRowForAReplay()
    {
        SetupApplication();
        var first = await _handler.Handle(Command(scope: "openid email", state: "rp-state"), CancellationToken.None);
        var handle = HandleIn(first.Value.RedirectUrl);
        var (token, userId) = SetupSession();

        var (result, code) = await RunAsync(() =>
            _handler.Handle(Resume(handle, idpSessionToken: token), CancellationToken.None));

        result.RedirectUrl.Should().StartWith($"{RedirectUri}?code=").And.EndWith("&state=rp-state");
        code!.UserId.Should().Be(userId);
        code.Scope.Should().Be("openid email");
        code.CodeChallenge.Should().Be(ValidChallenge);
        _store.Rows.Should().ContainSingle("a used request is not deleted: the back button replays authorize");

        var replay = await RunAsync(() => _handler.Handle(Resume(handle, idpSessionToken: token), CancellationToken.None));
        replay.Code.Should().NotBeNull();
    }

    [Fact]
    public async Task Resume_RunsEveryCheckAgain_AClientSwitchedOffSinceFailsAsAFreshRequest()
    {
        SetupApplication();
        var first = await _handler.Handle(Command(), CancellationToken.None);
        var handle = HandleIn(first.Value.RedirectUrl);
        SetupApplication(isActive: false);

        var result = await _handler.Handle(Resume(handle), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Should().Be(Auth.Domain.Errors.AuthErrors.InvalidClient);
    }

    [Fact]
    public async Task Resume_RunsEveryCheckAgain_ARedirectUriUnregisteredSinceFails()
    {
        var application = SetupApplication();
        var first = await _handler.Handle(Command(), CancellationToken.None);
        var handle = HandleIn(first.Value.RedirectUrl);
        application.LoadRedirectUris(["https://app.example.com/other"]);

        var result = await _handler.Handle(Resume(handle), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Should().Be(Auth.Domain.Errors.AuthErrors.InvalidRedirectUri);
    }

    #endregion

    #region T3: a resume that needs an accounts page again keeps its handle

    [Fact]
    public async Task Resume_ThatNeedsSignInAgain_ReusesTheHandle_AndStoresNoSecondRow()
    {
        SetupApplication();
        var first = await _handler.Handle(Command(), CancellationToken.None);
        var handle = HandleIn(first.Value.RedirectUrl);

        var again = await _handler.Handle(Resume(handle), CancellationToken.None);

        again.Value.RedirectUrl.Should().Be($"{Accounts}/login?client_id={ClientId}&auth_request={handle}");
        again.Value.IsLoginRedirect.Should().BeTrue();
        _store.Rows.Should().ContainSingle();
    }

    // Presentation hints: ui_locales and ui_theme ride to the accounts pages, resolved.

    [Theory]
    [MemberData(nameof(AccountsPages))]
    public async Task Authorize_ToAnAccountsPage_CarriesTheResolvedHints_AndNothingElse(string page)
    {
        var result = await ReachAsync(page, uiLocales: "ar-EG fr", uiTheme: "dark");

        var query = QueryOf(result.RedirectUrl);
        query.Keys.Should().BeEquivalentTo(["client_id", "auth_request", "ui_locales", "ui_theme"]);
        query["ui_locales"].Should().Be("ar", "the resolved language travels, never the tags as sent");
        query["ui_theme"].Should().Be("dark");
        query.Values.Should().NotContain(value => value.Contains("://"));
        _store.Rows.Should().ContainSingle().Which.Hints.Should().Be(PresentationHints.From("ar", "dark"));
    }

    [Fact]
    public async Task Authorize_UnusableHints_AreDefaultedOrDropped_NeverRefused()
    {
        SetupApplication();

        var result = await _handler.Handle(Command(uiLocales: "de nl", uiTheme: "blue"), CancellationToken.None);

        result.Value.IsLoginRedirect.Should().BeTrue("a presentation hint never turns a valid request into an error");
        var query = QueryOf(result.Value.RedirectUrl);
        query["ui_locales"].Should().Be("en", "tags were sent and none is supported: the pages show in English");
        query.Should().NotContainKey("ui_theme", "an unknown colour mode is dropped");
    }

    [Fact]
    public async Task Resume_ThatNeedsSignInAgain_CarriesTheStoredHints()
    {
        SetupApplication();
        var first = await _handler.Handle(Command(uiLocales: "fa", uiTheme: "light"), CancellationToken.None);
        var handle = HandleIn(first.Value.RedirectUrl);

        // The resume URL carries no hint: the stored request is their only way back.
        var again = await _handler.Handle(Resume(handle), CancellationToken.None);

        again.Value.RedirectUrl.Should().Be(
            $"{Accounts}/login?client_id={ClientId}&auth_request={handle}&ui_locales=fa&ui_theme=light");
    }

    [Fact]
    public async Task Authorize_WithHandlesOff_CarriesTheHintsBesideReturnTo()
    {
        _settings.AuthorizationRequestHandlesEnabled = false;
        SetupApplication();

        var result = await _handler.Handle(Command(uiLocales: "ur", uiTheme: "system"), CancellationToken.None);

        var query = QueryOf(result.Value.RedirectUrl);
        query.Keys.Should().BeEquivalentTo(["returnTo", "ui_locales", "ui_theme"]);
        query["ui_locales"].Should().Be("ur");
        query["ui_theme"].Should().Be("system");
        _store.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task Hints_NeverReachTheRelyingParty_OnACodeOrAnError()
    {
        // The hints shape this provider's pages; the relying party's redirect_uri
        // gets what OAuth defines for it and nothing more.
        SetupApplication();
        var (token, _) = SetupSession();

        var (issued, code) = await RunAsync(() => _handler.Handle(
            Command(idpSessionToken: token, uiLocales: "ar", uiTheme: "dark"), CancellationToken.None));
        var refused = (await _handler.Handle(
            Command(prompt: "none", uiLocales: "ar", uiTheme: "dark"), CancellationToken.None)).Value;

        code.Should().NotBeNull();
        issued.RedirectUrl.Should().StartWith($"{RedirectUri}?code=");
        refused.RedirectUrl.Should().Be($"{RedirectUri}?error=login_required&state=xyz");
        foreach (var url in new[] { issued.RedirectUrl, refused.RedirectUrl })
        {
            QueryOf(url).Keys.Should().NotContain("ui_locales").And.NotContain("ui_theme");
        }
    }

    // OI-348: an application that hides its panel says so on every accounts page, in one word, so a
    // first visit draws one column from its first frame. With the panel shown, no address changes.

    /// <summary>The four states of the two switches, and what each adds to an accounts page's address.</summary>
    private static readonly (bool PanelShown, bool LogoShown, string Added)[] PanelStates =
    [
        (true, true, ""),
        (true, false, ""),
        (false, true, "&login_panel=hidden"),
        (false, false, "&login_panel=hidden_no_logo"),
    ];

    public static TheoryData<string, bool, bool, string> PanelWordsOnPages
    {
        get
        {
            var cases = new TheoryData<string, bool, bool, string>();
            foreach (var page in new[] { "login", "register", "create-organization" })
            {
                foreach (var (panelShown, logoShown, added) in PanelStates)
                {
                    cases.Add(page, panelShown, logoShown, added);
                }
            }

            return cases;
        }
    }

    public static TheoryData<bool, bool, string> PanelWords
    {
        get
        {
            var cases = new TheoryData<bool, bool, string>();
            foreach (var (panelShown, logoShown, added) in PanelStates)
            {
                cases.Add(panelShown, logoShown, added);
            }

            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(PanelWordsOnPages))]
    public async Task Authorize_ToAnAccountsPage_SaysThatThePanelIsHidden_AndNothingWhileItIsShown(
        string page, bool panelShown, bool logoShown, string added)
    {
        _panel = (panelShown, logoShown);

        var result = await ReachAsync(page);

        var handle = HandleIn(result.RedirectUrl);
        result.RedirectUrl.Should().Be($"{Accounts}/{page}?client_id={ClientId}&auth_request={handle}{added}");
    }

    [Theory]
    [MemberData(nameof(PanelWords))]
    public async Task Authorize_WithHandlesOff_SaysThatThePanelIsHiddenBesideReturnTo(
        bool panelShown, bool logoShown, string added)
    {
        _settings.AuthorizationRequestHandlesEnabled = false;
        _panel = (panelShown, logoShown);
        SetupApplication();

        var result = await _handler.Handle(Command(), CancellationToken.None);

        // Beside the pending request, never inside it: the page sends that value back as it came.
        result.Value.RedirectUrl.Should().Be(
            $"{Accounts}/login?returnTo={Uri.EscapeDataString(OriginalUrl)}{added}");
    }

    [Fact]
    public async Task Resume_ThatNeedsSignInAgain_SaysHowThePanelIsNow_BesideTheStoredHints()
    {
        SetupApplication();
        var first = await _handler.Handle(Command(uiLocales: "fa", uiTheme: "light"), CancellationToken.None);
        var handle = HandleIn(first.Value.RedirectUrl);
        first.Value.RedirectUrl.Should().NotContain("login_panel");

        _panel = (PanelShown: false, LogoShown: true);
        SetupApplication();
        var again = await _handler.Handle(Resume(handle), CancellationToken.None);

        again.Value.RedirectUrl.Should().Be(
            $"{Accounts}/login?client_id={ClientId}&auth_request={handle}&ui_locales=fa&ui_theme=light&login_panel=hidden");
    }

    [Fact]
    public async Task ThePanelsWord_NeverReachesTheRelyingParty_OnACodeOrAnError()
    {
        _panel = (PanelShown: false, LogoShown: false);
        SetupApplication();
        var (token, _) = SetupSession();

        var (issued, code) = await RunAsync(() => _handler.Handle(Command(idpSessionToken: token), CancellationToken.None));
        var refused = (await _handler.Handle(Command(prompt: "none"), CancellationToken.None)).Value;

        code.Should().NotBeNull();
        QueryOf(issued.RedirectUrl).Keys.Should().BeEquivalentTo(["code", "state"]);
        refused.RedirectUrl.Should().Be($"{RedirectUri}?error=login_required&state=xyz");
    }

    [Theory]
    [MemberData(nameof(PanelWords))]
    public async Task TheExpiredPage_SaysThatThePanelIsHidden_AndNothingWhileItIsShown(
        bool panelShown, bool logoShown, string added)
    {
        _panel = (panelShown, logoShown);
        SetupApplication();

        var result = await _handler.Handle(Resume(handle: null), CancellationToken.None);

        result.Value.RedirectUrl.Should().Be($"{Accounts}/sign-in-expired?client_id={ClientId}{added}");
    }

    [Fact]
    public async Task TheExpiredPage_OfAnInactiveApplication_SaysNothingOfItsPanel()
    {
        _panel = (PanelShown: false, LogoShown: false);
        SetupApplication(isActive: false);

        var result = await _handler.Handle(Resume(handle: null), CancellationToken.None);

        result.Value.RedirectUrl.Should().Be($"{Accounts}/sign-in-expired");
    }

    [Fact]
    public async Task Resume_ThatNeedsAnOrganization_ReusesTheHandle()
    {
        var application = SetupApplication();
        SetupCreatorRole(application);
        var first = await _handler.Handle(Command(createOrganization: "true"), CancellationToken.None);
        var handle = HandleIn(first.Value.RedirectUrl);
        var (token, userId) = SetupSession();
        SetupOrganization(userId, null);

        var result = await _handler.Handle(Resume(handle, idpSessionToken: token), CancellationToken.None);

        result.Value.RedirectUrl.Should().Be(
            $"{Accounts}/create-organization?client_id={ClientId}&auth_request={handle}");
        _store.Rows.Should().ContainSingle();
    }

    [Fact]
    public async Task Resume_SkipOrganization_IssuesTheCodeWithoutAnOrganization_ForGood()
    {
        var application = SetupApplication();
        SetupCreatorRole(application);
        var (token, userId) = SetupSession();
        SetupOrganization(userId, null);
        var first = await _handler.Handle(
            Command(createOrganization: "true", idpSessionToken: token), CancellationToken.None);
        first.Value.RedirectUrl.Should().StartWith($"{Accounts}/create-organization?");
        var handle = HandleIn(first.Value.RedirectUrl);

        var (result, code) = await RunAsync(() => _handler.Handle(
            Resume(handle, skipOrganization: true, idpSessionToken: token), CancellationToken.None));

        result.RedirectUrl.Should().StartWith($"{RedirectUri}?code=");
        code.Should().NotBeNull();
        var row = _store.Rows.Should().ContainSingle().Subject;
        row.CreateOrganization.Should().BeFalse();
        _store.Cleared.Should().Equal(row.Id);

        // Persisted: a later trip through the same request does not ask again.
        var later = await RunAsync(() => _handler.Handle(Resume(handle, idpSessionToken: token), CancellationToken.None));
        later.Code.Should().NotBeNull();
    }

    [Fact]
    public async Task Resume_SkipOrganization_OnARequestThatAsksForNone_WritesNothing()
    {
        SetupApplication();
        var first = await _handler.Handle(Command(), CancellationToken.None);
        var handle = HandleIn(first.Value.RedirectUrl);

        await _handler.Handle(Resume(handle, skipOrganization: true), CancellationToken.None);

        _store.Cleared.Should().BeEmpty();
    }

    #endregion

    #region T4: anything else ends on the expired page, naming only an active application

    public static TheoryData<string?> MalformedHandles => new()
    {
        null,
        "",
        "abc",
        new string('A', 64),
        new string('a', 63),
        new string('a', 65),
        new string('g', 64),
        new string('a', 64) + "\n",
        " " + new string('a', 63),
        "https://evil.example.com/" + new string('a', 39),
    };

    [Fact]
    public void MalformedHandles_AreNotEmpty() => MalformedHandles.Count.Should().BeGreaterThan(0);

    [Theory]
    [MemberData(nameof(MalformedHandles))]
    public async Task Resume_MalformedHandle_GoesToTheExpiredPage_WithoutReadingTheStore(string? handle)
    {
        SetupApplication();

        var result = await _handler.Handle(Resume(handle), CancellationToken.None);

        result.Value.RedirectUrl.Should().Be($"{Accounts}/sign-in-expired?client_id={ClientId}");
        _store.Reads.Should().Be(0);
        _issued.Should().BeEmpty();
    }

    [Fact]
    public async Task Resume_UnknownHandle_GoesToTheExpiredPage()
    {
        SetupApplication();

        var result = await _handler.Handle(
            Resume(RandomNumberGenerator.GetHexString(64, lowercase: true)), CancellationToken.None);

        result.Value.RedirectUrl.Should().Be($"{Accounts}/sign-in-expired?client_id={ClientId}");
        _store.Reads.Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resume_ExpiredHandle_GoesToTheExpiredPage(bool storeReturnsExpiredRows)
    {
        // Both halves of the rule: the query filters on ExpiresAt, and the handler
        // checks again, so a store that returned an expired row resumes nothing.
        var application = SetupApplication();
        var (token, _) = SetupSession();
        var handle = RandomNumberGenerator.GetHexString(64, lowercase: true);
        StoreDirectly(handle, application.Id, DateTime.UtcNow.AddHours(-2), TimeSpan.FromMinutes(60));
        _store.ReturnExpiredRows = storeReturnsExpiredRows;

        var result = await _handler.Handle(Resume(handle, idpSessionToken: token), CancellationToken.None);

        result.Value.RedirectUrl.Should().Be($"{Accounts}/sign-in-expired?client_id={ClientId}");
        _issued.Should().BeEmpty();
    }

    public static TheoryData<string?, string?> MismatchedClients => new()
    {
        // The page names an active application: the expired page shows it.
        { OtherClientId, OtherClientId },
        // Not the same code to an ordinal comparison, and not an application here.
        { "crm", null },
        // Not an application at all, or not an active one: nothing is echoed.
        { "NOPE", null },
        { "INACTIVE", null },
        { null, null },
    };

    [Fact]
    public void MismatchedClients_AreNotEmpty() => MismatchedClients.Count.Should().BeGreaterThan(0);

    [Theory]
    [MemberData(nameof(MismatchedClients))]
    public async Task Resume_ClientIdThatIsNotTheStoredOnes_GoesToTheExpiredPage(
        string? presented, string? shown)
    {
        SetupApplication();
        SetupApplication(code: OtherClientId);
        SetupApplication(code: "INACTIVE", isActive: false);
        var first = await _handler.Handle(Command(), CancellationToken.None);
        var handle = HandleIn(first.Value.RedirectUrl);
        var (token, _) = SetupSession();

        var result = await _handler.Handle(
            Resume(handle, clientId: presented, idpSessionToken: token), CancellationToken.None);

        result.Value.RedirectUrl.Should().Be(shown is null
            ? $"{Accounts}/sign-in-expired"
            : $"{Accounts}/sign-in-expired?client_id={shown}");
        result.Value.RedirectUrl.Should().NotContain(handle);
        _issued.Should().BeEmpty("another client's request must never issue a code");
    }

    #endregion

    #region T5: with the switch off, the legacy shape returns and live handles still resume

    [Fact]
    public async Task SwitchOff_AuthorizeSendsTheLegacyReturnTo_AndStoresNothing()
    {
        _settings.AuthorizationRequestHandlesEnabled = false;
        SetupApplication();

        var result = await _handler.Handle(Command(), CancellationToken.None);

        result.Value.RedirectUrl.Should().Be($"{Accounts}/login?returnTo={Uri.EscapeDataString(OriginalUrl)}");
        _store.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task SwitchOff_ALiveHandleStillResumes_AndStillKeepsItsHandle()
    {
        SetupApplication();
        var first = await _handler.Handle(Command(), CancellationToken.None);
        var handle = HandleIn(first.Value.RedirectUrl);
        _settings.AuthorizationRequestHandlesEnabled = false;

        var again = await _handler.Handle(Resume(handle), CancellationToken.None);
        again.Value.RedirectUrl.Should().Be($"{Accounts}/login?client_id={ClientId}&auth_request={handle}");

        var (token, _) = SetupSession();
        var (result, code) = await RunAsync(() =>
            _handler.Handle(Resume(handle, idpSessionToken: token), CancellationToken.None));
        result.RedirectUrl.Should().StartWith($"{RedirectUri}?code=");
        code.Should().NotBeNull();
        _store.Rows.Should().ContainSingle();
    }

    [Fact]
    public void TheShippedDefault_IsOn_InTheSettingsClassAndTheRegistry()
    {
        // D-145-1 (b). The file value is pinned with the other production defaults.
        new IdentityProviderSettings().AuthorizationRequestHandlesEnabled.Should().BeTrue();
        Auth.Application.SystemSettings.SystemSettingsRegistry.Sections
            .Single(section => section.ConfigRoot == "IdentityProvider")
            .Fields.Single(field => field.Path == "AuthorizationRequestHandlesEnabled")
            .DefaultValue.Should().Be(true);
    }

    #endregion

    #region OI-150: the stored request replays its challenge, so its ticket answers its resume and nothing else

    [Fact]
    public async Task StepUp_TheStoredRequestResumesWithItsChallenge_ThroughTheOrganizationStepToItsCode()
    {
        // T7 through the stored row (handles on): every resume replays the
        // challenge the request was stored with, so the ticket raised on the
        // first trip answers each of them, and is spent with the code.
        var application = SetupApplication();
        SetupCreatorRole(application);
        _clock.Advance(TimeSpan.Zero);

        var first = await _handler.Handle(
            Command(prompt: "create login", createOrganization: "true"), CancellationToken.None);
        first.Value.RedirectUrl.Should().StartWith($"{Accounts}/register?client_id={ClientId}&auth_request=");
        var handle = HandleIn(first.Value.RedirectUrl);
        var cookie = first.Value.StepUpTicketToSet;
        cookie.Should().NotBeNull();

        // Signed up and signed in: the resume is proved and goes to the
        // organization page, the ticket unspent.
        _clock.Advance(TimeSpan.FromMinutes(8));
        var (token, userId) = SetupSession();
        SetupOrganization(userId, null);
        var toOrganization = await RunAsync(() => _handler.Handle(
            Resume(handle, idpSessionToken: token, stepUpTicket: cookie), CancellationToken.None));
        toOrganization.Result.RedirectUrl.Should().Be(
            $"{Accounts}/create-organization?client_id={ClientId}&auth_request={handle}");
        toOrganization.Result.ClearStepUpTicket.Should().BeFalse();
        toOrganization.Code.Should().BeNull();

        // The organization is set up inside the finish window; the page resumes.
        _clock.Advance(TimeSpan.FromMinutes(2));
        SetupOrganization(userId, Guid.NewGuid());
        var (result, code) = await RunAsync(() => _handler.Handle(
            Resume(handle, idpSessionToken: token, stepUpTicket: cookie), CancellationToken.None));

        result.RedirectUrl.Should().StartWith($"{RedirectUri}?code=");
        code!.CodeChallenge.Should().Be(ValidChallenge);
        result.ClearStepUpTicket.Should().BeTrue();
    }

    [Fact]
    public async Task StepUp_ATicketProvedForAStoredRequest_DoesNotAnswerANewRequest()
    {
        // T6 through the stored row: the next person's NEW request carries its
        // own challenge, and the first person's ticket does not answer it.
        var application = SetupApplication();
        SetupCreatorRole(application);
        _clock.Advance(TimeSpan.Zero);
        var first = await _handler.Handle(
            Command(prompt: "create login", createOrganization: "true"), CancellationToken.None);
        var handle = HandleIn(first.Value.RedirectUrl);
        var cookie = first.Value.StepUpTicketToSet;

        _clock.Advance(TimeSpan.FromMinutes(1));
        var (token, userId) = SetupSession();
        SetupOrganization(userId, null);
        (await _handler.Handle(Resume(handle, idpSessionToken: token, stepUpTicket: cookie), CancellationToken.None))
            .Value.RedirectUrl.Should().StartWith($"{Accounts}/create-organization?");

        _clock.Advance(TimeSpan.FromMinutes(2));
        var (result, code) = await RunAsync(() => _handler.Handle(
            Command(prompt: "login", idpSessionToken: token, stepUpTicket: cookie) with { CodeChallenge = new string('z', 43) },
            CancellationToken.None));

        result.IsLoginRedirect.Should().BeTrue();
        result.RedirectUrl.Should().StartWith($"{Accounts}/login?client_id={ClientId}&auth_request=");
        result.StepUpTicketToSet.Should().NotBeNull().And.NotBe(cookie);
        code.Should().BeNull();
    }

    [Fact]
    public async Task StepUp_TheStoredRequestSixMinutesAfterTheSignIn_AsksToAuthenticateAgain()
    {
        // T13 through the stored row: the page left open, or brought back with
        // the Back button, resumes the same handle after the finish window, and
        // the person authenticates again (registration, since the request
        // carries create, with its sign-in link).
        var application = SetupApplication();
        SetupCreatorRole(application);
        _clock.Advance(TimeSpan.Zero);
        var first = await _handler.Handle(
            Command(prompt: "create login", createOrganization: "true"), CancellationToken.None);
        var handle = HandleIn(first.Value.RedirectUrl);
        var cookie = first.Value.StepUpTicketToSet;

        _clock.Advance(TimeSpan.FromMinutes(1));
        var (token, userId) = SetupSession();
        SetupOrganization(userId, null);
        (await _handler.Handle(Resume(handle, idpSessionToken: token, stepUpTicket: cookie), CancellationToken.None))
            .Value.RedirectUrl.Should().StartWith($"{Accounts}/create-organization?");

        _clock.Advance(TimeSpan.FromMinutes(6));
        SetupOrganization(userId, Guid.NewGuid());
        var (result, code) = await RunAsync(() => _handler.Handle(
            Resume(handle, idpSessionToken: token, stepUpTicket: cookie), CancellationToken.None));

        result.IsLoginRedirect.Should().BeTrue();
        result.RedirectUrl.Should().Be($"{Accounts}/register?client_id={ClientId}&auth_request={handle}");
        result.StepUpTicketToSet.Should().NotBeNull();
        code.Should().BeNull();
    }

    #endregion

    #region OI-293 P1: the resource the sign-in is for (RFC 8707)

    private const string McpResource = "https://mcp.example.test/mcp";
    private const string FakeServer = "https://evil.example.test/mcp";
    private static readonly string InvalidTarget = $"{RedirectUri}?error=invalid_target&state=xyz";

    private Auth.Domain.Entities.Application SetupResourceApplication()
    {
        var application = SetupApplication();
        application.LoadResourceUri(McpResource);
        return application;
    }

    public static TheoryData<string, string?, bool> RefusedResources => new()
    {
        { "another server's address: the fake-server case (plan §6 case 5)", FakeServer, false },
        { "no resource at all", null, false },
        { "the address twice", McpResource, true },
        { "the address with a trailing slash", McpResource + "/", false },
        { "the address in another letter case", "https://MCP.example.test/mcp", false },
    };

    [Fact]
    public void RefusedResources_HasCases() => RefusedResources.Count.Should().BeGreaterThan(0);

    [Theory]
    [MemberData(nameof(RefusedResources))]
    public async Task Authorize_ApplicationWithAnAddress_RefusesAnyOtherResource_BeforeAnySignInPage(
        string because, string? resource, bool repeated)
    {
        SetupResourceApplication();
        var (token, _) = SetupSession();

        // Without a session (the sign-in page would come next) and with one (a code would).
        foreach (var session in new[] { null, token })
        {
            var (result, code) = await RunAsync(() => _handler.Handle(
                Command(idpSessionToken: session) with { Resource = resource, ResourceRepeated = repeated },
                CancellationToken.None));

            result.RedirectUrl.Should().Be(InvalidTarget, because);
            result.IsLoginRedirect.Should().BeFalse();
            code.Should().BeNull("no code for a sign-in that names another resource");
        }

        _store.Rows.Should().BeEmpty("a refused request is not stored");
        _issued.Should().BeEmpty();
        _logger.Entries.Should().Contain(entry => entry.Level == LogLevel.Information);
        _logger.Entries.Select(entry => entry.Message + " " + string.Join(" ", entry.Values))
            .Should().NotContain(line => line.Contains("example.test"), "the sent value is the client's text, never logged");
    }

    [Fact]
    public async Task Authorize_ApplicationWithAnAddress_ExactlyThatAddress_GoesOn()
    {
        SetupResourceApplication();

        var (toSignIn, noCode) = await RunAsync(() => _handler.Handle(
            Command() with { Resource = McpResource }, CancellationToken.None));
        toSignIn.IsLoginRedirect.Should().BeTrue();
        noCode.Should().BeNull();
        _store.Rows.Should().ContainSingle().Which.Resource.Should().Be(McpResource, "a resume checks it again");

        var (token, _) = SetupSession();
        var (signedIn, code) = await RunAsync(() => _handler.Handle(
            Command(idpSessionToken: token) with { Resource = McpResource }, CancellationToken.None));
        code.Should().NotBeNull();
        QueryOf(signedIn.RedirectUrl).Should().ContainKey("code").And.NotContainKey("error");
    }

    [Fact]
    public async Task Authorize_PromptNone_RefusesTheSameWay_AndClearsNoTicket()
    {
        SetupResourceApplication();
        var ticket = _stepUp.Issue(ClientId, ValidChallenge, _clock.UtcNow.AddSeconds(-2));

        var (silent, _) = await RunAsync(() => _handler.Handle(
            Command(prompt: "none", stepUpTicket: ticket) with { Resource = FakeServer }, CancellationToken.None));
        var (interactive, _) = await RunAsync(() => _handler.Handle(
            Command(stepUpTicket: ticket) with { Resource = FakeServer }, CancellationToken.None));

        silent.RedirectUrl.Should().Be(InvalidTarget);
        silent.ClearStepUpTicket.Should().BeFalse("prompt=none touches no ticket");
        interactive.RedirectUrl.Should().Be(InvalidTarget);
        interactive.ClearStepUpTicket.Should().BeTrue("an interactive request is over, and the ticket it raised with it");
    }

    public static TheoryData<string?, bool> IgnoredResources => new()
    {
        { "https://anything.example.test/", false },
        { "not an address at all", false },
        { McpResource, true },
    };

    [Fact]
    public void IgnoredResources_HasCases() => IgnoredResources.Count.Should().BeGreaterThan(0);

    [Theory]
    [MemberData(nameof(IgnoredResources))]
    public async Task Authorize_ApplicationWithoutAnAddress_EndsExactlyAsWithoutTheParameter(string? resource, bool repeated)
    {
        SetupApplication();
        var (token, _) = SetupSession();

        foreach (var session in new[] { null, token })
        {
            var (plain, plainCode) = await RunAsync(() => _handler.Handle(
                Command(idpSessionToken: session), CancellationToken.None));
            var (sent, sentCode) = await RunAsync(() => _handler.Handle(
                Command(idpSessionToken: session) with { Resource = resource, ResourceRepeated = repeated },
                CancellationToken.None));

            Outcome(sent, sentCode).Should().BeEquivalentTo(Outcome(plain, plainCode),
                "an application without a resource address ignores the parameter, as before it existed");
        }

        _store.Rows.Should().HaveCount(2).And.OnlyContain(row => row.Resource == null,
            "the parameter was ignored, and the client's unread text is not kept");
    }

    [Fact]
    public async Task Resume_ARequestStoredWithTheAddress_EndsWithACode()
    {
        SetupResourceApplication();
        var (toSignIn, _) = await RunAsync(() => _handler.Handle(
            Command() with { Resource = McpResource }, CancellationToken.None));
        var (token, _) = SetupSession();

        var (resumed, code) = await RunAsync(() => _handler.Handle(
            Resume(HandleIn(toSignIn.RedirectUrl), idpSessionToken: token), CancellationToken.None));

        code.Should().NotBeNull("the stored resource is the application's address, checked again on the resume");
        QueryOf(resumed.RedirectUrl).Should().ContainKey("code").And.NotContainKey("error");
    }

    [Fact]
    public async Task Resume_AfterTheAdministratorChangedTheAddress_IsRefused()
    {
        var application = SetupResourceApplication();
        var (toSignIn, _) = await RunAsync(() => _handler.Handle(
            Command() with { Resource = McpResource }, CancellationToken.None));
        application.SetResourceUri("https://mcp.example.test/v2", Guid.NewGuid());
        var (token, _) = SetupSession();

        var (resumed, code) = await RunAsync(() => _handler.Handle(
            Resume(HandleIn(toSignIn.RedirectUrl), idpSessionToken: token), CancellationToken.None));

        resumed.RedirectUrl.Should().Be(InvalidTarget);
        code.Should().BeNull();
    }

    #endregion

    #region OI-326 PR E: R1 and the person's code budget

    /// <summary>
    /// T-E5: a source at its ceiling stores nothing, and the handler returns the refusal the API answers with
    /// its rate limiter's 429: no redirect, no handle, no ticket.
    /// </summary>
    [Fact]
    public async Task Authorize_SourceAtItsCeiling_StoresNothing_AndAnswersTheRefusal()
    {
        SetupApplication();
        var refusal = new PendingRequestRefusal(_clock.UtcNow.AddMinutes(13), OnWideLayer: false);
        _store.RefuseWith = refusal;

        var result = await _handler.Handle(Command(prompt: "login"), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Should().Be(TestAuthorizationRequestLimits.Refused);
        _limits.PendingRefusals.Should().Equal(refusal);
        _store.Rows.Should().BeEmpty();
        _store.Ceilings.Should().Equal(_limits.Ceiling);
    }

    /// <summary>
    /// Review of #233, finding 3: a source this instance already found full is refused before anything is read
    /// or written: no handle is made and the database is not asked. Deliberate break: store whatever the limits
    /// say; red.
    /// </summary>
    [Fact]
    public async Task Authorize_SourceKnownFull_IsRefusedBeforeTheDatabase()
    {
        SetupApplication();
        _limits.KnownFull = true;

        var result = await _handler.Handle(Command(), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Should().Be(TestAuthorizationRequestLimits.Refused);
        _store.Ceilings.Should().BeEmpty("the database is not asked");
        _store.Rows.Should().BeEmpty();
        _generated.Should().BeEmpty("no handle is made");
    }

    /// <summary>T-E5: the stored request counts where its source says, against both layers' ceilings.</summary>
    [Fact]
    public async Task Authorize_ToAnAccountsPage_CountsTheStoredRequestOnItsSource()
    {
        SetupApplication();
        _limits.Ceiling = new PendingRequestCeiling(
            "cross-site-navigation:ip:2001:db8:1:2::/64", "cross-site-navigation:ip48:2001:db8:1::/48", 1_200, 60_000);

        var result = await _handler.Handle(Command(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _store.Ceilings.Should().Equal(_limits.Ceiling);
        _store.Rows.Should().ContainSingle();
    }

    /// <summary>
    /// T-E7: a resume that lands on an accounts page again stores no new pending request, so nothing counts it,
    /// even where its source is full (owner, row 473).
    /// </summary>
    [Fact]
    public async Task Resume_ThatNeedsSignInAgain_CountsNothing()
    {
        SetupApplication();
        var handle = HandleIn((await _handler.Handle(Command(), CancellationToken.None)).Value.RedirectUrl);
        _store.RefuseWith = new PendingRequestRefusal(_clock.UtcNow.AddMinutes(1), OnWideLayer: false);

        var again = await _handler.Handle(Resume(handle), CancellationToken.None);

        again.IsError.Should().BeFalse("a full source refuses new requests, never a resume");
        again.Value.IsLoginRedirect.Should().BeTrue();
        _store.Ceilings.Should().ContainSingle("only the first authorize counted");
        _limits.CodesAsked.Should().BeEmpty();
    }

    /// <summary>
    /// T-E6 and T-E7: a resume that issues a code takes one from its person first, and the stored request then
    /// counts on that person, at R1's number. Deliberate breaks: issue the code without taking one; leave the
    /// request on its source; each red.
    /// </summary>
    [Fact]
    public async Task Resume_IssuingACode_TakesOneFromItsPerson_AndCompletesTheRequestOnThem()
    {
        SetupApplication();
        var handle = HandleIn((await _handler.Handle(Command(), CancellationToken.None)).Value.RedirectUrl);
        var stored = _store.Rows.Single();
        var (token, userId) = SetupSession();

        var (result, code) = await RunAsync(() => _handler.Handle(Resume(handle, idpSessionToken: token), CancellationToken.None));

        result.RedirectUrl.Should().StartWith($"{RedirectUri}?code=");
        code!.UserId.Should().Be(userId);
        _limits.CodesAsked.Should().Equal(userId);
        _store.Completions.Should().Equal((stored.Id, userId, 1_200));
    }

    /// <summary>
    /// T-E6: the completion never refuses: a person who already holds the ceiling of completed requests still
    /// signs in, the request staying on its source (the statement decides:
    /// <c>AuthorizationRequestPersistenceTests.CompleteAsync_MovesTheRequestToItsPerson_OnlyUnderTheirCeiling</c>).
    /// </summary>
    [Fact]
    public async Task Resume_APersonAtTheirCeilingOfCompletedRequests_StillSignsIn()
    {
        SetupApplication();
        var handle = HandleIn((await _handler.Handle(Command(), CancellationToken.None)).Value.RedirectUrl);
        var (token, _) = SetupSession();
        _limits.Completed = 0;

        var (_, code) = await RunAsync(() => _handler.Handle(Resume(handle, idpSessionToken: token), CancellationToken.None));

        code.Should().NotBeNull("the sign-in completes whatever the person holds");
        _store.Completions.Should().ContainSingle().Which.Ceiling.Should().Be(0);
    }

    /// <summary>T-E7: a fresh authorize with a live session takes one code from its person, and completes nothing.</summary>
    [Fact]
    public async Task Authorize_WithALiveSession_TakesOneCodeFromItsPerson()
    {
        SetupApplication();
        var (token, userId) = SetupSession();

        var (_, code) = await RunAsync(() => _handler.Handle(Command(idpSessionToken: token), CancellationToken.None));

        code.Should().NotBeNull();
        _limits.CodesAsked.Should().Equal(userId);
        _store.Completions.Should().BeEmpty("no stored request led to this code");
    }

    /// <summary>
    /// T-E7: a code past its person's budget is refused before anything is written: no code, and the session's
    /// use not recorded. Deliberate break: issue a code without taking one; red.
    /// </summary>
    [Fact]
    public async Task Authorize_WithALiveSession_ACodePastThePersonsBudget_IsRefused_AndNothingIsWritten()
    {
        SetupApplication();
        var (token, userId) = SetupSession();
        _limits.CodesLeft[userId] = 0;

        var result = await _handler.Handle(Command(idpSessionToken: token), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Should().Be(TestAuthorizationRequestLimits.Refused);
        _issued.Should().BeEmpty();
        _sessions.Verify(
            r => r.RecordActivityAsync(It.IsAny<Guid>(), It.IsAny<DateTime>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    #endregion

    /// <summary>
    /// The table as the handler sees it: rows by handle hash, live until they expire.
    /// </summary>
    private sealed class InMemoryAuthorizationRequests : IAuthorizationRequestRepository
    {
        public List<AuthorizationRequest> Rows { get; } = [];
        public List<Guid> Cleared { get; } = [];
        public int Reads { get; private set; }
        public Exception? FailInsertWith { get; set; }

        /// <summary>A store whose query forgot the expiry filter, to prove the handler's own check.</summary>
        public bool ReturnExpiredRows { get; set; }

        /// <summary>What the next insert answers instead of storing the request (R1); null stores it.</summary>
        public PendingRequestRefusal? RefuseWith { get; set; }

        /// <summary>The ceiling each insert was asked to count under, in order.</summary>
        public List<PendingRequestCeiling> Ceilings { get; } = [];

        /// <summary>Each completion asked for: the row, the person and the ceiling.</summary>
        public List<(Guid Id, Guid UserId, int Ceiling)> Completions { get; } = [];

        public Task<PendingRequestRefusal?> TryCreateAsync(
            AuthorizationRequest request, PendingRequestCeiling ceiling, CancellationToken cancellationToken)
        {
            if (FailInsertWith is not null)
            {
                throw FailInsertWith;
            }

            Ceilings.Add(ceiling);
            if (RefuseWith is { } refusal)
            {
                return Task.FromResult<PendingRequestRefusal?>(refusal);
            }

            Rows.Should().NotContain(row => row.HandleHash == request.HandleHash, "the handle hash is unique");
            Rows.Add(request);
            return Task.FromResult<PendingRequestRefusal?>(null);
        }

        public Task CompleteAsync(Guid id, Guid userId, int ceiling, DateTime nowUtc, CancellationToken cancellationToken)
        {
            Completions.Add((id, userId, ceiling));
            return Task.CompletedTask;
        }

        public Task<AuthorizationRequest?> GetLiveByHandleHashAsync(
            CredentialHashCandidates candidates, DateTime nowUtc, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult(Rows.SingleOrDefault(row =>
                candidates.Contains(row.HandleHash) && (ReturnExpiredRows || row.ExpiresAt > nowUtc)));
        }

        public Task ClearCreateOrganizationAsync(Guid id, CancellationToken cancellationToken)
        {
            Cleared.Add(id);
            return Task.CompletedTask;
        }

        public Task<int> CleanupExpiredAsync(DateTime olderThanUtc, int batchSize, CancellationToken cancellationToken)
            => Task.FromResult(Rows.RemoveAll(row => row.ExpiresAt < olderThanUtc));
    }
}
