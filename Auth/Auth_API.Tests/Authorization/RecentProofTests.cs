using System.Text.RegularExpressions;
using Auth.Application.Behaviors;
using Auth.Application.Common;
using Auth.Application.DTOs;
using Auth.Application.Features.Notifications.DeleteNotificationLayout;
using Auth.Application.Features.Notifications.DeleteNotificationTemplate;
using Auth.Application.Features.Notifications.PublishNotificationLayout;
using Auth.Application.Features.Notifications.PublishNotificationTemplate;
using Auth.Application.Features.Notifications.RollbackNotificationTemplate;
using Auth.Application.Features.Notifications.SendTestNotification;
using Auth.Application.Features.Notifications.UnpublishNotificationTemplate;
using Auth.Application.Features.Permissions.GrantPermissionToUsers;
using Auth.Application.Features.Roles.AssignRoleToUsers;
using Auth.Application.Features.Roles.GrantRolePermission;
using Auth.Application.Features.SystemSettings.ResetSystemSettings;
using Auth.Application.Features.SystemSettings.UpdateSystemSettings;
using Auth.Application.Features.Users.AssignRole;
using Auth.Application.Features.Users.DeleteUser;
using Auth.Application.Features.Users.GrantUserPermission;
using Auth.Application.Features.Users.HardDeleteUser;
using Auth.Application.Interfaces;
using Auth.Application.SystemSettings;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Authorization;
using Auth_API.Modules.UserManagement.Controllers;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Authorization;

/// <summary>
/// What an administrator does only just after proving who they are (owner decision, 2026-12-21):
/// delete an account, destroy one, give authority over the platform, and change the settings, every
/// section since OI-341; and, since OI-342, put an email's template or layout live, or take one away.
/// A session left open, or stolen, reaches none of them.
/// </summary>
public class RecentProofTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Session = Guid.NewGuid();
    private static readonly Guid Target = Guid.NewGuid();

    // ── The requests that always need it ─────────────────────────────────────

    /// <summary>Every request marked; the settings sections are walked one by one below.</summary>
    public static TheoryData<string> Marked => new()
    {
        "delete", "permanent delete", "save Email", "reset Email",
        "notification publish-template", "notification rollback-template", "notification unpublish-template",
        "notification delete-template", "notification publish-layout", "notification delete-layout",
    };

    private static INeedsRecentSignIn Request(string name) => name.Split(' ') switch
    {
        ["delete"] => new DeleteUserCommand(Target) { DeletedBy = Actor, ActorSessionId = Session },
        ["permanent", _] => new HardDeleteUserCommand(Target) { DeletedBy = Actor, ActorSessionId = Session },
        ["save", var section] => new UpdateSystemSettingsCommand(section, default, null, Actor) { ActorSessionId = Session },
        ["reset", var section] => new ResetSystemSettingsCommand(section, Actor) { ActorSessionId = Session },
        ["notification", "publish-template"] =>
            new PublishNotificationTemplateCommand(Target, Target, default) { PublishedBy = Actor, ActorSessionId = Session },
        ["notification", "rollback-template"] => new RollbackNotificationTemplateCommand(Target, Target) { RolledBackBy = Actor, ActorSessionId = Session },
        ["notification", "unpublish-template"] => new UnpublishNotificationTemplateCommand(Target, Target) { UnpublishedBy = Actor, ActorSessionId = Session },
        ["notification", "delete-template"] => new DeleteNotificationTemplateCommand(Target) { DeletedBy = Actor, ActorSessionId = Session },
        ["notification", "publish-layout"] => new PublishNotificationLayoutCommand(Target, default) { PublishedBy = Actor, ActorSessionId = Session },
        ["notification", "delete-layout"] => new DeleteNotificationLayoutCommand(Target) { DeletedBy = Actor, ActorSessionId = Session },
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    /// <remarks>Deliberate break, verified red: the actor read from another field.</remarks>
    [Theory]
    [MemberData(nameof(Marked))]
    public void AMarkedRequest_NamesItsAdministratorAndSession(string name)
    {
        var request = Request(name);

        request.ActorId.Should().Be(Actor);
        request.ActorSessionId.Should().Be(Session);
    }

    [Fact]
    public void NoOtherRequestIsMarked_WithoutBeingListedHere() =>
        typeof(INeedsRecentSignIn).Assembly.GetTypes()
            .Where(type => type is { IsClass: true } && typeof(INeedsRecentSignIn).IsAssignableFrom(type))
            .Should().BeEquivalentTo(
            [
                typeof(DeleteUserCommand), typeof(HardDeleteUserCommand),
                typeof(UpdateSystemSettingsCommand), typeof(ResetSystemSettingsCommand),
                typeof(PublishNotificationTemplateCommand), typeof(RollbackNotificationTemplateCommand), typeof(UnpublishNotificationTemplateCommand),
                typeof(DeleteNotificationTemplateCommand), typeof(PublishNotificationLayoutCommand), typeof(DeleteNotificationLayoutCommand),
            ]);

    /// <summary>
    /// Through a real container, as Program.cs registers it: the marked request is refused before its
    /// handler runs.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the refusal not returned.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThePipeline_RunsTheHandler_OnlyAfterARecentProof(bool proved)
    {
        var guard = GrantProofs.Guard(proved);
        var handler = new Mock<IRequestHandler<DeleteUserCommand, ErrorOr<Success>>>();
        handler.Setup(h => h.Handle(It.IsAny<DeleteUserCommand>(), It.IsAny<CancellationToken>())).ReturnsAsync(Result.Success);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssemblyContaining<RecentProofTests>();
            cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(RecentSignInBehavior<,>));
        });
        services.AddSingleton(guard.Object);
        services.AddSingleton(handler.Object);
        await using var provider = services.BuildServiceProvider();

        var result = await provider.GetRequiredService<ISender>()
            .Send(new DeleteUserCommand(Target) { DeletedBy = Actor, ActorSessionId = Session });

        guard.Verify(g => g.EnsureRecentSignInAsync(Actor, Session, It.IsAny<CancellationToken>()), Times.Once);
        handler.Verify(h => h.Handle(It.IsAny<DeleteUserCommand>(), It.IsAny<CancellationToken>()), Times.Exactly(proved ? 1 : 0));
        if (proved)
        {
            result.IsError.Should().BeFalse();
        }
        else
        {
            result.FirstError.Should().Be(AuthErrors.ReauthenticationRequired);
        }
    }

    /// <summary>
    /// The registry is the list: a section added to it later is asked about with no word here.
    /// </summary>
    /// <remarks>Deliberate break, verified red: one section let through.</remarks>
    [Fact]
    public async Task EverySettingsSection_IsSavedAndReset_OnlyAfterARecentProof()
    {
        SystemSettingsRegistry.Sections.Should().NotBeEmpty();

        foreach (var section in SystemSettingsRegistry.Sections)
        {
            var guard = GrantProofs.Guard(proved: false);
            Task<ErrorOr<SystemSettingsSectionDto>> NotReached(CancellationToken _) =>
                throw new InvalidOperationException($"{section.Key} reached its handler without a proof");

            var saved = await new RecentSignInBehavior<UpdateSystemSettingsCommand, ErrorOr<SystemSettingsSectionDto>>(guard.Object)
                .Handle((UpdateSystemSettingsCommand)Request($"save {section.Key}"), NotReached, CancellationToken.None);
            var reset = await new RecentSignInBehavior<ResetSystemSettingsCommand, ErrorOr<SystemSettingsSectionDto>>(guard.Object)
                .Handle((ResetSystemSettingsCommand)Request($"reset {section.Key}"), NotReached, CancellationToken.None);

            saved.FirstError.Should().Be(AuthErrors.ReauthenticationRequired, section.Key);
            reset.FirstError.Should().Be(AuthErrors.ReauthenticationRequired, section.Key);
        }
    }

    // ── Giving authority over the platform ───────────────────────────────────

    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IRoleRepository> _roles = new();
    private readonly Mock<IPermissionRepository> _permissions = new();
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<ISender> _sender = new();
    private readonly Guid _application = Guid.NewGuid();

    /// <summary>
    /// One grant, by somebody who holds <paramref name="holds"/>: of a role or a permission, on the
    /// platform or inside an application, with a permission in it or none.
    /// </summary>
    private async Task<IErrorOr> GiveAsync(string grant, Mock<IReauthenticationGuard> guard, string holds = "*")
    {
        var inside = grant.EndsWith("inside an application", StringComparison.Ordinal) ? _application : (Guid?)null;
        var permission = TestHelpers.CreatePermission(code: "users:read", applicationId: grant.StartsWith("add", StringComparison.Ordinal) ? inside : null);
        var role = TestHelpers.CreateRole(applicationId: grant.StartsWith("add", StringComparison.Ordinal) || grant.Contains("everybody") ? inside : null);
        _users.Setup(r => r.GetByIdAsync(Target, It.IsAny<CancellationToken>())).ReturnsAsync(TestHelpers.CreateUser(id: Target));
        _roles.Setup(r => r.GetByIdAsync(role.Id, It.IsAny<CancellationToken>())).ReturnsAsync(role);
        _applications.Setup(r => r.GetByIdAsync(_application, It.IsAny<CancellationToken>())).ReturnsAsync(TestHelpers.CreateApplication(id: _application));
        _permissions.Setup(r => r.GetByIdAsync(permission.Id, It.IsAny<CancellationToken>())).ReturnsAsync(permission);
        _permissions.Setup(r => r.GetUserEffectivePermissionsAsync(Actor, It.IsAny<CancellationToken>())).ReturnsAsync([holds]);
        _permissions.Setup(r => r.GetRolePermissionsAsync(role.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(grant.StartsWith("add", StringComparison.Ordinal) || grant.Contains("empty") ? [] : [permission]);
        var (rules, factor, app, proof) = (Held.GrantGuard(_permissions), TestHelpers.CreatePlatformGrantFactorGuard(),
            TestHelpers.CreatePasswordOrAppGuard(), new PlatformGrantProof(guard.Object));
        var ct = CancellationToken.None;

        return grant.Replace(" inside an application", "") switch
        {
            "a role" or "an empty role" => await new AssignRoleCommandHandler(
                    _users.Object, _roles.Object, _applications.Object, _permissions.Object, rules, factor, app, proof,
                    TestHelpers.CreateApplicationAccessWriter(), Mock.Of<IPublisher>(), Mock.Of<ILogger<AssignRoleCommandHandler>>())
                .Handle(new AssignRoleCommand(Target, role.Id, ApplicationId: inside) { AssignedBy = Actor, ActorSessionId = Session }, ct),
            "a permission" => await new GrantUserPermissionCommandHandler(
                    _users.Object, _permissions.Object, _applications.Object, rules, factor, app, proof,
                    TestHelpers.CreateApplicationAccessWriter(), Mock.Of<IPublisher>(), Mock.Of<ILogger<GrantUserPermissionCommandHandler>>())
                .Handle(new GrantUserPermissionCommand(Target, permission.Id, inside) { GrantedBy = Actor, ActorSessionId = Session }, ct),
            "add a permission to a role" => await new GrantRolePermissionCommandHandler(
                    _roles.Object, _permissions.Object, rules, factor, app, proof, Mock.Of<IPublisher>(), Mock.Of<ILogger<GrantRolePermissionCommandHandler>>())
                .Handle(new GrantRolePermissionCommand(role.Id, permission.Id) { GrantedBy = Actor, ActorSessionId = Session }, ct),
            "a role to everybody chosen" => await new AssignRoleToUsersCommandHandler(_roles.Object, _permissions.Object, rules, proof, _sender.Object)
                .Handle(new AssignRoleToUsersCommand(role.Id, [Target]) { AssignedBy = Actor, ActorSessionId = Session }, ct),
            "a permission to everybody chosen" => await new GrantPermissionToUsersCommandHandler(_permissions.Object, rules, proof, _sender.Object)
                .Handle(new GrantPermissionToUsersCommand(permission.Id, [Target]) { GrantedBy = Actor, ActorSessionId = Session }, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(grant)),
        };
    }

    private void NothingWasGiven()
    {
        _roles.Verify(r => r.AssignToUserAsync(It.IsAny<UserRole>(), It.IsAny<CancellationToken>()), Times.Never);
        _users.Verify(r => r.GrantPermissionAsync(It.IsAny<UserPermission>(), It.IsAny<CancellationToken>()), Times.Never);
        _permissions.Verify(r => r.GrantToRoleAsync(It.IsAny<RolePermission>(), It.IsAny<CancellationToken>()), Times.Never);
        _sender.VerifyNoOtherCalls();
    }

    /// <remarks>Deliberate breaks, verified red, one per handler: its check dropped.</remarks>
    [Theory]
    [InlineData("a role")]
    [InlineData("a permission")]
    [InlineData("add a permission to a role")]
    [InlineData("a role to everybody chosen")]
    [InlineData("a permission to everybody chosen")]
    public async Task AuthorityOverThePlatform_IsGiven_OnlyAfterARecentProof(string grant)
    {
        var guard = GrantProofs.Guard(proved: false);

        var result = await GiveAsync(grant, guard);

        result.Errors!.Single().Should().Be(AuthErrors.ReauthenticationRequired);
        guard.Verify(g => g.EnsureRecentSignInAsync(Actor, Session, It.IsAny<CancellationToken>()), Times.Once,
            "one answer for the whole request, whoever is chosen");
        NothingWasGiven();
    }

    /// <remarks>Deliberate break, verified red: the scope not looked at; what the role carries not looked at.</remarks>
    [Theory]
    [InlineData("a role inside an application")]
    [InlineData("a permission inside an application")]
    [InlineData("add a permission to a role inside an application")]
    [InlineData("an empty role")]
    public async Task ARoleInsideAnApplication_AndOneThatCarriesNothing_AskForNoProof(string grant)
    {
        var guard = GrantProofs.Guard(proved: false);

        var result = await GiveAsync(grant, guard);

        result.IsError.Should().BeFalse();
        guard.VerifyNoOtherCalls();
    }

    /// <remarks>Deliberate break, verified red: the proof asked first.</remarks>
    [Theory]
    [InlineData("a role")]
    [InlineData("a permission")]
    [InlineData("add a permission to a role")]
    public async Task WhoeverMayNotGiveIt_IsToldSo_AndNotAskedToProveAnything(string grant)
    {
        var guard = GrantProofs.Guard(proved: false);

        var result = await GiveAsync(grant, guard, holds: "applications:update");

        result.Errors!.Single().Should().Be(PermissionErrors.CannotGrantHigherPermission);
        guard.VerifyNoOtherCalls();
        NothingWasGiven();
    }

    // ── The wiring no unit test runs ─────────────────────────────────────────

    /// <summary>
    /// Every endpoint that sends one of these requests names the session its token belongs to: left
    /// out, the request would be refused for everybody, forever.
    /// </summary>
    [Fact]
    public void EveryEndpoint_HandsOnTheSession()
    {
        string[] commands =
        [
            nameof(DeleteUserCommand), nameof(HardDeleteUserCommand), nameof(AssignRoleCommand), nameof(GrantUserPermissionCommand),
            nameof(GrantRolePermissionCommand), nameof(AssignRoleToUsersCommand), nameof(GrantPermissionToUsersCommand),
            nameof(UpdateSystemSettingsCommand), nameof(ResetSystemSettingsCommand),
            nameof(PublishNotificationTemplateCommand), nameof(RollbackNotificationTemplateCommand), nameof(UnpublishNotificationTemplateCommand),
            nameof(DeleteNotificationTemplateCommand), nameof(PublishNotificationLayoutCommand), nameof(DeleteNotificationLayoutCommand),
            nameof(SendTestNotificationCommand),
        ];
        var controllers = Directory.GetFiles(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_API", "Modules"), "*Controller.cs", SearchOption.AllDirectories)
            .Select(File.ReadAllText)
            .ToList();

        foreach (var command in commands)
        {
            var calls = controllers.SelectMany(source => Regex.Matches(source, $@"new {command}\([^;]*;").Select(m => m.Value)).ToList();
            calls.Should().ContainSingle($"{command} is sent from one endpoint")
                .Which.Should().Contain("ActorSessionId = GetCurrentSessionId()");
        }
    }

    [Fact]
    public void TheApi_RegistersTheProof()
    {
        var program = File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_API", "Program.cs"));

        program.Should().Contain("typeof(Auth.Application.Behaviors.RecentSignInBehavior<,>)")
            .And.Contain("AddScoped<Auth.Application.Common.PlatformGrantProof>()");
    }

    // ── Destroying an account has a permission of its own ────────────────────

    /// <remarks>Deliberate break, verified red: users:manage again.</remarks>
    [Fact]
    public void DestroyingAnAccount_TakesAPermissionOfItsOwn()
    {
        typeof(UsersController).GetMethod(nameof(UsersController.HardDeleteUser))!
            .GetCustomAttributes(inherit: true).OfType<RequirePermissionAttribute>()
            .Should().ContainSingle().Which.Permission.Should().Be(PermissionCodes.Users.Purge).And.Be("users:purge");
    }

    /// <summary>
    /// "Can manage users but not roles or permissions": the seed gives the built-in role its codes one
    /// by one, and the upgrade takes the wildcard from a database that has it, before the seed runs.
    /// </summary>
    /// <remarks>Deliberate breaks, verified red: the wildcard back in the seed; the upgrade after the seed; its guard dropped.</remarks>
    [Fact]
    public void TheUserManagerRole_IsWhatItsDescriptionSays()
    {
        var database = Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo");
        var seed = File.ReadAllText(Path.Combine(database, "Scripts", "SeedData", "18_PlatformPermissions.sql"));
        Regex.Matches(seed, @"\(N'user-manager', N'([^']+)'\)").Select(m => m.Groups[1].Value).Should().BeEquivalentTo(
            [
                PermissionCodes.Users.Read, PermissionCodes.Users.Create, PermissionCodes.Users.Update, PermissionCodes.Users.Delete,
                PermissionCodes.Users.Manage, PermissionCodes.Users.ResetTwoFactor, PermissionCodes.Roles.Read,
            ]);

        var post = File.ReadAllText(Path.Combine(database, "PostDeployment", "Script.PostDeployment.sql"));
        Regex.Matches(post, @"^:r .*\\(\S+\.sql)", RegexOptions.Multiline).Select(m => m.Groups[1].Value).Should()
            .ContainInConsecutiveOrder(["2026-12-21_NarrowUserManagerRole.sql", "18_PlatformPermissions.sql"],
                "the seed adds users:purge, whose absence is what tells the upgrade it has not run");

        var upgrade = File.ReadAllText(Path.Combine(database, "Scripts", "Upgrades", "2026-12-21_NarrowUserManagerRole.sql"));
        Regex.Replace(Regex.Replace(upgrade, @"--[^\n]*", " "), @"\s+", " ").Should()
            .Contain("IF NOT EXISTS (SELECT 1 FROM [dbo].[Permissions] WHERE [Code] = N'users:purge') BEGIN DELETE rp")
            .And.Contain("r.[Code] = N'user-manager' AND r.[ApplicationId] IS NULL AND p.[Code] = N'users:*'");
    }
}
