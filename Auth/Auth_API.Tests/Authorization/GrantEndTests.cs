using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.Features.ApiKeys.Common;
using Auth.Application.Features.ApiKeys.CreateApiKey;
using Auth.Application.Features.ApiKeys.RotateApiKey;
using Auth.Application.Features.Applications.GrantApplicationAccess;
using Auth.Application.Features.Applications.UpdateApplication;
using Auth.Application.Features.Organizations.AssignAppRole;
using Auth.Application.Features.Permissions.GrantPermissionToUsers;
using Auth.Application.Features.Roles.AssignRoleToUsers;
using Auth.Application.Features.Roles.CreateRole;
using Auth.Application.Features.Roles.GrantRolePermission;
using Auth.Application.Features.Users.AssignRole;
using Auth.Application.Features.Users.CreateUsers;
using Auth.Application.Features.Users.GrantUserPermission;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Access;
using Auth_API.Tests.ApplicationManagement.Commands;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging;
using OrgGrant = Auth.Application.Features.Organizations.GrantPermission;

namespace Auth_API.Tests.Authorization;

/// <summary>
/// Nobody gives authority for longer than they hold it (OI-341, T8). Every path that hands something
/// over is asked here through its own handler, by an administrator whose permission ends on a known
/// day.
/// </summary>
/// <remarks>
/// Deliberate breaks, verified red: the comparison dropped from <see cref="HeldPermission"/>; the
/// nearest end taken for one code instead of the farthest; a rotation that moves the old key's end later.
/// </remarks>
public class GrantEndTests
{
    /// <summary>When what the administrator holds ends.</summary>
    private static readonly DateTime End = DateTime.UtcNow.Date.AddDays(30).AddHours(21);

    private static readonly Guid Giver = Guid.NewGuid();
    private static readonly Guid Person = Guid.NewGuid();
    private static readonly Guid Application = Guid.NewGuid();
    private static readonly Guid Organization = Guid.NewGuid();
    private const string Code = "crm:leads:read";

    /// <summary>The paths whose grant has an end date of its own.</summary>
    private static readonly string[] Dated =
    [
        "a role", "a permission", "a role to everybody chosen", "a permission to everybody chosen",
        "access to an application with a role", "an API key", "a new key for an old one",
        "a role in an organization", "a permission in an organization",
    ];

    /// <summary>The paths that give with no end: what a role or a setting gives lasts as long as it does.</summary>
    private static readonly string[] Endless =
    [
        "a permission added to a role", "the role of whoever creates an organization", "the role every member gets",
        "accounts created with a role, by message", "accounts created with a role, by hand",
    ];

    public static TheoryData<string> DatedPaths => new(Dated);

    public static TheoryData<string> EndlessPaths => new(Endless);

    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IRoleRepository> _roles = new();
    private readonly Mock<IPermissionRepository> _permissions = new();
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IOrganizationRepository> _organizations = new();
    private readonly Mock<IApiKeyRepository> _keys = new();
    private readonly Mock<IApplicationAccessRepository> _access = new();
    private readonly Mock<ISender> _sender = new();
    private readonly Role _role = TestHelpers.CreateRole(applicationId: Application);
    private readonly Permission _permission = TestHelpers.CreatePermission(code: Code, applicationId: Application);

    public GrantEndTests()
    {
        _users.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => TestHelpers.CreateUser(id: id));
        _roles.Setup(r => r.GetByIdAsync(_role.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_role);
        _permissions.Setup(r => r.GetByIdAsync(_permission.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_permission);
        _permissions.Setup(r => r.GetRolePermissionsAsync(_role.Id, It.IsAny<CancellationToken>())).ReturnsAsync([_permission]);
        _applications.Setup(r => r.GetByIdAsync(Application, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateApplication(id: Application, accessMode: ApplicationAccessMode.Everyone));
        _access.Setup(r => r.CreateGrantIfAbsentAsync(It.IsAny<ApplicationUserAccess>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

        _organizations.Setup(r => r.GetByIdAsync(Organization, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateOrganization(id: Organization, isActive: true));
        _organizations.Setup(r => r.GetMembershipAsync(Organization, Person, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateOrganizationUser(organizationId: Organization, userId: Person));
        _organizations.Setup(r => r.IsApplicationEnabledAsync(Organization, Application, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _organizations.Setup(r => r.AssignAppRoleAsync(It.IsAny<OrganizationUserRole>(), It.IsAny<CancellationToken>())).ReturnsAsync(Guid.NewGuid());
        _organizations.Setup(r => r.GrantPermissionAsync(It.IsAny<OrganizationUserPermission>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((OrganizationUserPermission grant, CancellationToken _) => grant);

        _keys.Setup(r => r.CreateAsync(It.IsAny<ApiKey>(), It.IsAny<IReadOnlyCollection<ApiKeyScope>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ApiKey key, IReadOnlyCollection<ApiKeyScope> _, CancellationToken _) => key);
        _keys.Setup(r => r.TryRotateAsync(It.IsAny<ApiKey>(), It.IsAny<ApiKey>(), It.IsAny<IReadOnlyCollection<ApiKeyScope>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _sender.Setup(s => s.Send(It.IsAny<AssignRoleCommand>(), It.IsAny<CancellationToken>())).ReturnsAsync((ErrorOr<Success>)Result.Success);
        _sender.Setup(s => s.Send(It.IsAny<GrantUserPermissionCommand>(), It.IsAny<CancellationToken>())).ReturnsAsync((ErrorOr<bool>)true);
    }

    /// <summary>What the giver holds, on the platform or in the organization: everywhere the path may look.</summary>
    private void TheGiverHolds(params HeldPermission[] held)
    {
        _permissions.Setup(r => r.GetUserEffectiveGrantsAsync(Giver, It.IsAny<CancellationToken>())).ReturnsAsync(held);
        _organizations.Setup(r => r.GetEffectiveGrantsAsync(Organization, Giver, Application, It.IsAny<CancellationToken>())).ReturnsAsync(held);
    }

    private Task<IErrorOr> GiveAsync(string path, DateTime? endsAt) => path switch
    {
        "a role" => Answer(new AssignRoleCommandHandler(
                _users.Object, _roles.Object, _applications.Object, _permissions.Object, new PermissionGrantGuard(_permissions.Object),
                TestHelpers.CreatePlatformGrantFactorGuard(), TestHelpers.CreatePasswordOrAppGuard(), GrantProofs.Given(),
                TestHelpers.CreateApplicationAccessWriter(_access, new Mock<IPublisher>()), Mock.Of<IPublisher>(), Log<AssignRoleCommandHandler>())
            .Handle(new AssignRoleCommand(Person, _role.Id, endsAt) { AssignedBy = Giver }, default)),
        "a permission" => Answer(new GrantUserPermissionCommandHandler(
                _users.Object, _permissions.Object, _applications.Object, new PermissionGrantGuard(_permissions.Object),
                TestHelpers.CreatePlatformGrantFactorGuard(), TestHelpers.CreatePasswordOrAppGuard(), GrantProofs.Given(),
                TestHelpers.CreateApplicationAccessWriter(_access, new Mock<IPublisher>()), Mock.Of<IPublisher>(), Log<GrantUserPermissionCommandHandler>())
            .Handle(new GrantUserPermissionCommand(Person, _permission.Id, Application, endsAt) { GrantedBy = Giver }, default)),
        "a role to everybody chosen" => Answer(new AssignRoleToUsersCommandHandler(
                _roles.Object, _permissions.Object, new PermissionGrantGuard(_permissions.Object), GrantProofs.Given(), _sender.Object)
            .Handle(new AssignRoleToUsersCommand(_role.Id, [Person, Guid.NewGuid()], endsAt) { AssignedBy = Giver }, default)),
        "a permission to everybody chosen" => Answer(new GrantPermissionToUsersCommandHandler(
                _permissions.Object, new PermissionGrantGuard(_permissions.Object), GrantProofs.Given(), _sender.Object)
            .Handle(new GrantPermissionToUsersCommand(_permission.Id, [Person, Guid.NewGuid()], endsAt) { GrantedBy = Giver }, default)),
        "access to an application with a role" => Answer(new GrantApplicationAccessCommandHandler(
                _applications.Object, TestHelpers.CreateApplicationAccessWriter(_access, new Mock<IPublisher>()), _users.Object, _roles.Object,
                _permissions.Object, new PermissionGrantGuard(_permissions.Object), Mock.Of<IPublisher>(), Log<GrantApplicationAccessCommandHandler>())
            .Handle(new GrantApplicationAccessCommand(Application, Person, _role.Id, endsAt) { GrantedBy = Giver }, default)),
        "an API key" => Answer(new CreateApiKeyCommandHandler(
                _keys.Object, _applications.Object, Generator(), KeyScopes(), Mock.Of<IPublisher>(), Log<CreateApiKeyCommandHandler>())
            .Handle(new CreateApiKeyCommand(Application, "A key", ExpiresAt: endsAt, PermissionIds: [_permission.Id]) { CreatedBy = Giver }, default)),
        "a new key for an old one" => RotateAsync(endsAt),
        "a role in an organization" => Answer(new AssignAppRoleCommandHandler(
                _organizations.Object, _users.Object,
                new OrganizationApplicationRoleCheck(_organizations.Object, _applications.Object, _roles.Object, _permissions.Object, InOrganization()),
                Mock.Of<IPublisher>(), Log<AssignAppRoleCommandHandler>())
            .Handle(new AssignAppRoleCommand(Organization, Person, Application, _role.Id, endsAt) { AssignedBy = Giver }, default)),
        "a permission in an organization" => Answer(new OrgGrant.GrantPermissionCommandHandler(
                _organizations.Object, _applications.Object, _permissions.Object, _users.Object, InOrganization(),
                Mock.Of<IPublisher>(), Log<OrgGrant.GrantPermissionCommandHandler>())
            .Handle(new OrgGrant.GrantPermissionCommand(Organization, Person, Application, _permission.Id, endsAt) { GrantedBy = Giver }, default)),
        "a permission added to a role" => AddToARoleAsync(),
        "the role of whoever creates an organization" => ConfigureAsync(new UpdateApplicationCommand(
            Application, "CRM", AccessMode: ApplicationAccessMode.Everyone, AllowOrganizationCreation: true, OrganizationCreatorRoleId: _role.Id)),
        "the role every member gets" => ConfigureAsync(new UpdateApplicationCommand(
            Application, "CRM", AccessMode: ApplicationAccessMode.Everyone, DefaultMemberRoleId: _role.Id)),
        "accounts created with a role, by message" => Answer(new CreateUsersWithWelcomeCommandHandler(Creation(), _sender.Object)
            .Handle(new CreateUsersWithWelcomeCommand([NewPerson(null)]) { CreatedBy = Giver }, default)),
        "accounts created with a role, by hand" => Answer(new CreateUsersCommandHandler(Creation(), null!, _sender.Object)
            .Handle(new CreateUsersCommand([NewPerson("Strong-Pass-1!")], RequirePasswordChange: true) { CreatedBy = Giver }, default)),
        _ => throw new ArgumentOutOfRangeException(nameof(path), path, null),
    };

    private static async Task<IErrorOr> Answer<T>(Task<ErrorOr<T>> call) => await call;

    private static ILogger<T> Log<T>() => Mock.Of<ILogger<T>>();

    private ApiKeyScopePolicy KeyScopes() => new(_permissions.Object, new PermissionGrantGuard(_permissions.Object));

    private OrganizationGrantGuard InOrganization() => new(_organizations.Object, _permissions.Object);

    private static IApiKeyGenerator Generator()
    {
        var generator = new Mock<IApiKeyGenerator>();
        generator.Setup(g => g.Generate(It.IsAny<string>())).Returns(new GeneratedApiKey("ak_prod_plain", "ak_prod_", "selector16chars0", "hash"));
        return generator.Object;
    }

    private BulkAccountCreation Creation() => new(
        _roles.Object, _permissions.Object, new PermissionGrantGuard(_permissions.Object), GrantProofs.Given(),
        TestHelpers.CreatePlatformMfaPolicy(enforce: false), _sender.Object, Mock.Of<IPublisher>(),
        TestHelpers.CreateOptions(new EmailSettings { Enabled = true }));

    private NewAccount NewPerson(string? password) =>
        new("new@example.com", "Rana", "Haddad", password, null, "ar", null, AccountType.User, _role.Id);

    /// <summary>The replacement lives until the old key's own date, and the grace period asked for here is longer.</summary>
    private Task<IErrorOr> RotateAsync(DateTime? endsAt)
    {
        var old = TestHelpers.CreateApiKey(applicationId: Application, expiresAt: endsAt);
        _keys.Setup(r => r.GetByIdAsync(old.Id, It.IsAny<CancellationToken>())).ReturnsAsync(old);
        _keys.Setup(r => r.GetScopePermissionIdsAsync(old.Id, It.IsAny<CancellationToken>())).ReturnsAsync([_permission.Id]);

        return Answer(new RotateApiKeyCommandHandler(
                _keys.Object, Generator(), KeyScopes(), Mock.Of<IPublisher>(), TimeProvider.System, Log<RotateApiKeyCommandHandler>())
            .Handle(new RotateApiKeyCommand(old.Id, GracePeriodMinutes: 60 * 24 * 400, RotatedBy: Giver), default));
    }

    private Task<IErrorOr> AddToARoleAsync()
    {
        var empty = TestHelpers.CreateRole(applicationId: Application);
        _roles.Setup(r => r.GetByIdAsync(empty.Id, It.IsAny<CancellationToken>())).ReturnsAsync(empty);
        _permissions.Setup(r => r.GetRolePermissionsAsync(empty.Id, It.IsAny<CancellationToken>())).ReturnsAsync([]);

        return Answer(new GrantRolePermissionCommandHandler(
                _roles.Object, _permissions.Object, new PermissionGrantGuard(_permissions.Object), TestHelpers.CreatePlatformGrantFactorGuard(),
                TestHelpers.CreatePasswordOrAppGuard(), GrantProofs.Given(), Mock.Of<IPublisher>(), Log<GrantRolePermissionCommandHandler>())
            .Handle(new GrantRolePermissionCommand(empty.Id, _permission.Id) { GrantedBy = Giver }, default));
    }

    private Task<IErrorOr> ConfigureAsync(UpdateApplicationCommand change) => Answer(new UpdateApplicationCommandHandler(
            _applications.Object, Mock.Of<ICredentialRevocationService>(), Mock.Of<IAuthorizationCodeRepository>(), ApplicationTestImages.Composer(),
            new ApplicationRoleUsabilityCheck(_roles.Object, _permissions.Object), new PermissionGrantGuard(_permissions.Object),
            ApplicationTestImages.Guard(new Mock<IUploadedImageRepository>()), Mock.Of<IPublisher>(),
            new Auth.Infrastructure.MediatRDomainEventDispatcher(Mock.Of<IPublisher>()), Log<UpdateApplicationCommandHandler>())
        .Handle(change with { ModifiedBy = Giver }, default));

    /// <summary>The calls that write, or that hand the act on to the command that does.</summary>
    private IEnumerable<IInvocation> Writes()
    {
        string[] writes =
        [
            "AssignToUserAsync", "GrantPermissionAsync", "GrantToRoleAsync", "CreateGrantAsync", "CreateGrantIfAbsentAsync", "CreateAsync",
            "TryRotateAsync", "AssignAppRoleAsync", "UpdateAsync", "Send",
        ];

        return new Mock[] { _users, _roles, _permissions, _applications, _organizations, _keys, _access, _sender }
            .SelectMany(mock => mock.Invocations).Where(call => writes.Contains(call.Method.Name));
    }

    private void NothingWasGiven() => Writes().Should().BeEmpty();

    /// <summary>The end of everything written that has one, whatever the path writes.</summary>
    private List<DateTime?> EndsWritten() =>
        [.. Writes().SelectMany(call => call.Arguments)
            .Where(written => written.GetType().GetProperty("ExpiresAt") is not null)
            .Select(written => (DateTime?)written.GetType().GetProperty("ExpiresAt")!.GetValue(written))];

    private static HeldPermission[] Until(DateTime? end) =>
        [new(Code, end), new("applications:update", end)];

    [Theory]
    [MemberData(nameof(DatedPaths))]
    public async Task AGrantThatOutlivesTheGivers_IsRefused_NamingTheDate(string path)
    {
        TheGiverHolds(Until(End));

        foreach (var endsAt in new DateTime?[] { null, End.AddMinutes(1) })
        {
            var result = await GiveAsync(path, endsAt);

            var error = result.Errors.Should().ContainSingle($"{path}, ending {endsAt?.ToString("u") ?? "never"}").Subject;
            error.Code.Should().Be("Permission.CannotGrantBeyondOwnEnd");
            error.Type.Should().Be(ErrorType.Forbidden);
            error.Description.Should().Contain(End.ToString("u"));
            error.Metadata!["args"].Should().BeEquivalentTo(new object[] { End.ToString("u") });
        }

        NothingWasGiven();
    }

    [Theory]
    [MemberData(nameof(DatedPaths))]
    public async Task AGrantThatEndsWithTheGivers_OrBeforeIt_IsGiven(string path)
    {
        TheGiverHolds(Until(End));

        foreach (var endsAt in new[] { End, End.AddDays(-1) })
        {
            foreach (var mock in new Mock[] { _users, _roles, _permissions, _organizations, _keys, _access, _sender })
            {
                mock.Invocations.Clear();
            }

            var result = await GiveAsync(path, endsAt);

            result.IsError.Should().BeFalse($"{path}, ending {endsAt:u}: {(result.IsError ? result.Errors![0].Code : null)}");
            EndsWritten().Should().NotBeEmpty(path).And.OnlyContain(end => end == endsAt, $"{path} writes the end that was asked about");
        }
    }

    /// <summary>
    /// Inside an application the giver also needs what the application's own page asks for, for as
    /// long as the grant lasts.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the codes of the role alone, at each of the three paths that name them themselves.</remarks>
    [Fact]
    public async Task InsideAnApplication_TheGiversHoldOnTheApplicationCounts_OnEveryPath()
    {
        TheGiverHolds(new(Code, null), new("applications:update", End));

        // In an organization the authority is the organization's own, and never the application's page.
        foreach (var path in Dated.Concat(Endless).Where(path => !path.Contains("in an organization")))
        {
            var result = await GiveAsync(path, null);

            result.Errors.Should().ContainSingle(path).Which.Code.Should().Be("Permission.CannotGrantBeyondOwnEnd", path);
        }

        NothingWasGiven();
    }

    [Theory]
    [MemberData(nameof(EndlessPaths))]
    public async Task WhatIsGivenWithNoEnd_IsRefused_ToAGiverWhoseOwnEnds(string path)
    {
        TheGiverHolds(Until(End));

        var result = await GiveAsync(path, null);

        result.Errors.Should().ContainSingle(path).Which.Code.Should().Be("Permission.CannotGrantBeyondOwnEnd");
        NothingWasGiven();
    }

    /// <summary>The same permission from a second role, or through a wildcard, with no end.</summary>
    [Fact]
    public async Task ASecondWayWithNoEnd_LiftsTheLimit_OnEveryPath()
    {
        TheGiverHolds([.. Until(End), new("crm:*", null), new("applications:update", null)]);

        foreach (var path in Dated.Concat(Endless).Where(path => path != "accounts created with a role, by hand"))
        {
            var result = await GiveAsync(path, null);

            result.IsError.Should().BeFalse($"{path}: {(result.IsError ? result.Errors![0].Code : null)}");
        }
    }

    // ── The comparison itself ────────────────────────────────────────────────

    private static ErrorOr<Success> MayGrant(string[] codes, DateTime? endsAt, params HeldPermission[] held) =>
        HeldPermission.EnsureMayGrant(held, codes, endsAt);

    [Fact]
    public void OneCode_ReachesAsFarAsItsFarthestWay_AndSeveralCodesAsFarAsTheNearest()
    {
        var (near, far) = (End, End.AddDays(10));

        MayGrant(["a:read"], far, new("a:read", near), new("a:*", far)).IsError.Should().BeFalse("the wildcard reaches further");
        MayGrant(["a:read", "b:read"], near, new("a:read", near), new("b:read", far)).IsError.Should().BeFalse();
        MayGrant(["a:read", "b:read"], far, new("a:read", near), new("b:read", far))
            .FirstError.Should().BeEquivalentTo(PermissionErrors.CannotGrantBeyondOwnEnd(near), "the first code ends sooner");
        MayGrant(["b:read", "a:read"], null, new("a:read", near), new("b:read", null))
            .FirstError.Should().BeEquivalentTo(PermissionErrors.CannotGrantBeyondOwnEnd(near), "in either order");
        MayGrant(["a:read"], null, new HeldPermission("a:read", null)).IsError.Should().BeFalse();
    }

    [Fact]
    public void WhatIsNotHeld_IsStillTheOldRefusal_WhateverTheDates() =>
        MayGrant(["a:read", "b:read"], End.AddDays(-1), new HeldPermission("a:read", End))
            .FirstError.Should().Be(PermissionErrors.CannotGrantHigherPermission);

    // ── No path that this list does not know ─────────────────────────────────

    /// <summary>
    /// The question without an end is for what gives nothing: a role nobody has yet, and an act on an
    /// account that holds something. A path that gives asks the other one.
    /// </summary>
    /// <remarks>Deliberate break, verified red: a path that gives, asking this one.</remarks>
    [Fact]
    public void OnlyWhatGivesNothing_AsksWithoutAnEnd() =>
        ApiSourceScan.ProductionSources()
            .Where(file => file.Source.Contains(".EnsureCoversAsync(", StringComparison.Ordinal))
            .Select(file => Path.GetFileNameWithoutExtension(file.File))
            .Should().BeEquivalentTo("CreateRoleCommandHandler", "ResetUserTwoFactorCommandHandler", "TwoFactorResetAdministrators");

    /// <summary>
    /// Each path gives the guard the end it writes. The invitation and its acceptance, which name a
    /// role with no end, are asked in the tests of their own handlers.
    /// </summary>
    /// <remarks>Deliberate break, verified red: an end of its own given to a path that writes another.</remarks>
    [Fact]
    public void EveryCallOfTheGuards_SaysTheEndItGives()
    {
        var calls = ApiSourceScan.ProductionSources()
            .Where(file => file.File.Contains("Auth.Application", StringComparison.Ordinal))
            .SelectMany(file => System.Text.RegularExpressions.Regex.Matches(
                    file.Source, @"(?:\.EnsureCanGrantAsync|\.EnsureAssignableAsync|_scopePolicy\.ResolveAsync)\((?<args>(?:[^()]|\((?<d>)|\)(?<-d>))*)\)")
                .Select(call => $"{Path.GetFileNameWithoutExtension(file.File)}: {EndOf(call.Groups["args"].Value)}"))
            .Order(StringComparer.Ordinal)
            .ToList();

        calls.Should().Equal(new[]
        {
            "AcceptInvitationCommandHandler: grantEndsAt: null",
            "ApiKeyScopePolicy: keyEndsAt",
            "AssignAppRoleCommandHandler: request.ExpiresAt",
            "AssignRoleCommandHandler: request.ExpiresAt",
            "AssignRoleToUsersCommandHandler: request.ExpiresAt",
            "BulkAccountCreation: grantEndsAt: null",
            "CreateApiKeyCommandHandler: request.ExpiresAt",
            "GrantApplicationAccessCommandHandler: request.ExpiresAt",
            "GrantPermissionCommandHandler: request.ExpiresAt",
            "GrantPermissionToUsersCommandHandler: request.ExpiresAt",
            "GrantRolePermissionCommandHandler: grantEndsAt: null",
            "GrantUserPermissionCommandHandler: request.ExpiresAt",
            "InviteMemberCommandHandler: grantEndsAt: null",
            "OrganizationApplicationRoleCheck: grantEndsAt",
            "RotateApiKeyCommandHandler: existingKey.ExpiresAt",
            "UpdateApplicationCommandHandler: grantEndsAt: null",
            "UpdateApplicationCommandHandler: grantEndsAt: null",
        });

        static string EndOf(string arguments) =>
            System.Text.RegularExpressions.Regex.Match(arguments, @"grantEndsAt: null|request\.ExpiresAt|existingKey\.ExpiresAt|\bgrantEndsAt\b|\bkeyEndsAt\b").Value;
    }
}
