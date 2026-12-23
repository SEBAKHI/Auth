using System.Text.Json;
using System.Text.RegularExpressions;
using Auth.Application.Configuration;
using Auth.Application.Features.Users.CreateUser;
using Auth.Application.Features.Users.SetAccountType;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Primitives;
using Auth.Infrastructure.Persistence;
using Auth_API.Authorization;
using Auth_API.Modules.AuditLog.EventHandlers;
using Auth_API.Modules.UserManagement.Contracts;
using Auth_API.Modules.UserManagement.Controllers;
using Auth_API.Modules.UserManagement.EventHandlers;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AuditLogEntity = Auth.Domain.Entities.AuditLog;

namespace Auth_API.Tests.UserManagement;

/// <summary>
/// The account type (owner, 2026-12-21): the team or a person who uses the applications. It is set
/// by itself, can be changed by hand, sorts the console's lists and grants nothing.
/// </summary>
public class AccountTypeTests
{
    private static readonly Guid Administrator = Guid.NewGuid();

    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IPermissionRepository> _permissions = new();
    private readonly Mock<IDomainEventDispatcher> _dispatcher = new();
    private readonly List<IDomainEvent> _dispatched = [];

    public AccountTypeTests()
    {
        _users.Setup(r => r.SetAccountTypeAsync(It.IsAny<Guid>(), It.IsAny<AccountType>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _dispatcher
            .Setup(d => d.DispatchEventsAsync(It.IsAny<AggregateRoot>(), It.IsAny<CancellationToken>()))
            .Callback((AggregateRoot root, CancellationToken _) => _dispatched.AddRange(root.DomainEvents))
            .Returns(Task.CompletedTask);
    }

    private User Account(AccountType type)
    {
        var user = TestHelpers.CreateUser(accountType: type);
        _users.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        return user;
    }

    private void VerifyWritten(Guid userId, AccountType type, Times times) =>
        _users.Verify(r => r.SetAccountTypeAsync(userId, type, Administrator, It.IsAny<CancellationToken>()), times);

    // ── Where a new account goes ─────────────────────────────────────────────

    [Fact]
    public void AnAccountAPersonOpensForThemself_IsAUser()
    {
        User.Create("a@one.example", "hash", "A", "B", Guid.Empty).AccountType.Should().Be(AccountType.User);
        User.CreateFromExternalProvider("b@one.example", "A", "B", Guid.Empty).AccountType.Should().Be(AccountType.User);
    }

    /// <remarks>Deliberate break, verified red: the request's type not handed to the command.</remarks>
    [Theory]
    [InlineData("", AccountType.Team)]
    [InlineData(",\"accountType\":\"User\"", AccountType.User)]
    [InlineData(",\"accountType\":\"Team\"", AccountType.Team)]
    public async Task AnAccountAnAdministratorCreates_JoinsTheTeam_UnlessTheySayOtherwise(string member, AccountType expected)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Auth_API.Common.ApiJsonOptions.Apply(options);
        var request = JsonSerializer.Deserialize<CreateUserRequest>(
            "{\"email\":\"new@example.com\",\"password\":\"ValidPass1!\",\"firstName\":\"New\",\"lastName\":\"User\"" + member + "}", options)!;
        CreateUserCommand? sent = null;
        var sender = new Mock<ISender>();
        sender.Setup(s => s.Send(It.IsAny<CreateUserCommand>(), It.IsAny<CancellationToken>()))
            .Callback((IRequest<ErrorOr<Auth.Application.DTOs.UserDto>> command, CancellationToken _) => sent = (CreateUserCommand)command)
            .ReturnsAsync((ErrorOr<Auth.Application.DTOs.UserDto>)new Auth.Application.DTOs.UserDto());

        var controller = new UsersController(sender.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        await controller.CreateUser(request, CancellationToken.None);

        sent!.AccountType.Should().Be(expected);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void ATypeThatDoesNotExist_IsRefused(int value)
    {
        var type = (AccountType)value;

        new SetAccountTypeCommandValidator().Validate(new SetAccountTypeCommand(Guid.NewGuid(), type, Administrator))
            .Errors.Should().ContainSingle().Which.ErrorCode.Should().Be(UserErrors.AccountTypeInvalid.Code);
        new CreateUserCommandValidator().Validate(new CreateUserCommand("a@one.example", "ValidPass1!", "A", "B", AccountType: type))
            .Errors.Should().ContainSingle().Which.ErrorCode.Should().Be(UserErrors.AccountTypeInvalid.Code);
    }

    // ── Moving one by hand ───────────────────────────────────────────────────

    private SetAccountTypeCommandHandler Handler() => new(
        _users.Object, AccountRules.Policy(), _dispatcher.Object, new Mock<ILogger<SetAccountTypeCommandHandler>>().Object);

    /// <remarks>Deliberate breaks, verified red: the row not written; the event not dispatched.</remarks>
    [Theory]
    [InlineData(AccountType.User, AccountType.Team)]
    [InlineData(AccountType.Team, AccountType.User)]
    public async Task MovingAnAccount_WritesTheTypeAlone_AndAnnouncesTheMove(AccountType from, AccountType to)
    {
        var user = Account(from);

        var result = await Handler().Handle(new SetAccountTypeCommand(user.Id, to, Administrator), CancellationToken.None);

        result.IsError.Should().BeFalse();
        VerifyWritten(user.Id, to, Times.Once());
        _users.Verify(r => r.UpdateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()), Times.Never);
        _dispatched.Should().Equal(new AccountTypeChangedEvent(user.Id, from, to, Administrator));
    }

    [Fact]
    public async Task MovingAnAccountToWhereItIs_DoesNothing()
    {
        var user = Account(AccountType.Team);

        var result = await Handler().Handle(new SetAccountTypeCommand(user.Id, AccountType.Team, Administrator), CancellationToken.None);

        result.IsError.Should().BeFalse();
        VerifyWritten(user.Id, AccountType.Team, Times.Never());
        _dispatched.Should().BeEmpty();
    }

    /// <remarks>Deliberate break, verified red: the statement's answer ignored.</remarks>
    [Fact]
    public async Task AMoveAnotherRequestJustMade_IsAnnouncedOnce()
    {
        var user = Account(AccountType.User);
        _users.Setup(r => r.SetAccountTypeAsync(user.Id, AccountType.Team, Administrator, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await Handler().Handle(new SetAccountTypeCommand(user.Id, AccountType.Team, Administrator), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _dispatched.Should().BeEmpty("the request whose statement changed the row announced it");
    }

    /// <remarks>Deliberate break, verified red: the policy not asked.</remarks>
    [Fact]
    public async Task TheSystemAccount_IsNeverMoved()
    {
        var system = TestHelpers.CreateUser(id: WellKnownUserIds.System, accountType: AccountType.Team);
        _users.Setup(r => r.GetByIdAsync(system.Id, It.IsAny<CancellationToken>())).ReturnsAsync(system);

        var result = await Handler().Handle(new SetAccountTypeCommand(system.Id, AccountType.User, Administrator), CancellationToken.None);

        result.FirstError.Code.Should().Be(UserErrors.CannotModifySystemUser.Code);
        VerifyWritten(system.Id, AccountType.User, Times.Never());
    }

    /// <remarks>Deliberate break, verified red: the endpoint opened to users:read.</remarks>
    [Fact]
    public void MovingAnAccount_TakesThePermissionToEditOne() =>
        typeof(UsersController).GetMethod(nameof(UsersController.SetAccountType))!
            .GetCustomAttributes(inherit: true).OfType<RequirePermissionAttribute>()
            .Should().ContainSingle().Which.Permission.Should().Be(PermissionCodes.Users.Update);

    [Fact]
    public async Task AnUnknownAccount_IsNotFound()
    {
        var result = await Handler().Handle(new SetAccountTypeCommand(Guid.NewGuid(), AccountType.Team, Administrator), CancellationToken.None);

        result.FirstError.Type.Should().Be(ErrorType.NotFound);
    }

    // ── Joining the team with a permission on the platform ───────────────────

    private PlatformAuthorityAccountTypeEventHandler Joiner() => new(
        _users.Object, _permissions.Object, _dispatcher.Object, new Mock<ILogger<PlatformAuthorityAccountTypeEventHandler>>().Object);

    private static readonly Guid RoleId = Guid.NewGuid();

    private void TheRoleCarries(params string[] codes) =>
        _permissions.Setup(p => p.GetRolePermissionsAsync(RoleId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(codes.Select(code => TestHelpers.CreatePermission(code: code)).ToList());

    private static RoleAssignedEvent RoleOn(User user, Guid? applicationId = null) =>
        new(user.Id, RoleId, "A role", Administrator, applicationId);

    [Fact]
    public async Task APlatformRoleThatCarriesAPermission_BringsAUserIntoTheTeam()
    {
        var user = Account(AccountType.User);
        TheRoleCarries("users:read");

        await Joiner().Handle(RoleOn(user), CancellationToken.None);

        VerifyWritten(user.Id, AccountType.Team, Times.Once());
        _dispatched.Should().Equal(new AccountTypeChangedEvent(user.Id, AccountType.User, AccountType.Team, Administrator));
    }

    [Fact]
    public async Task APermissionGivenDirectlyOnThePlatform_BringsAUserIntoTheTeam()
    {
        var user = Account(AccountType.User);

        await Joiner().Handle(
            new UserPermissionGrantedEvent(user.Id, Guid.NewGuid(), "users:read", null, null, Administrator), CancellationToken.None);

        VerifyWritten(user.Id, AccountType.Team, Times.Once());
    }

    /// <summary>
    /// The seeded "user" role is a platform role without a permission, and may be anybody's. What the
    /// account held before does not count: an administrator moved it out of the team knowing it.
    /// </summary>
    /// <remarks>Deliberate breaks, verified red: the check dropped; the account asked instead of the role.</remarks>
    [Fact]
    public async Task APlatformRoleWithoutAnyPermission_MovesNobody()
    {
        var user = Account(AccountType.User);
        TheRoleCarries();
        _permissions.Setup(p => p.GetUserEffectivePermissionsAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(["users:read"]);

        await Joiner().Handle(RoleOn(user), CancellationToken.None);

        VerifyWritten(user.Id, AccountType.Team, Times.Never());
    }

    /// <remarks>Deliberate break, verified red: the scope check dropped.</remarks>
    [Fact]
    public async Task ARoleInsideAnApplication_MovesNobody()
    {
        var user = Account(AccountType.User);
        TheRoleCarries("users:read");

        await Joiner().Handle(RoleOn(user, Guid.NewGuid()), CancellationToken.None);

        VerifyWritten(user.Id, AccountType.Team, Times.Never());
        _dispatched.Should().BeEmpty();
    }

    /// <remarks>Deliberate break, verified red: the catch dropped.</remarks>
    [Fact]
    public async Task AFailureToMove_NeverFailsTheGrantThatCausedIt()
    {
        var user = Account(AccountType.User);
        _permissions.Setup(p => p.GetRolePermissionsAsync(RoleId, It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());

        var act = () => Joiner().Handle(RoleOn(user), CancellationToken.None);

        await act.Should().NotThrowAsync("the role is already given");
    }

    // ── The record ───────────────────────────────────────────────────────────

    [Fact]
    public async Task TheAuditEntry_SaysWhoMovedWhom_FromWhereToWhere()
    {
        AuditLogEntity? written = null;
        var audit = new Mock<IAuditLogRepository>();
        audit.Setup(a => a.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>()))
            .Callback((AuditLogEntity log, CancellationToken _) => written = log);
        var moved = Guid.NewGuid();

        await new AccountTypeChangedAuditEventHandler(audit.Object, new Mock<ILogger<AccountTypeChangedAuditEventHandler>>().Object)
            .Handle(new AccountTypeChangedEvent(moved, AccountType.Team, AccountType.User, Administrator), CancellationToken.None);

        written!.Action.Should().Be("user.account-type-changed");
        written.UserId.Should().Be(moved);
        written.PerformedBy.Should().Be(Administrator);
        written.AdditionalData.Should().Contain("\"from\":\"Team\"").And.Contain("\"to\":\"User\"");
    }

    // ── The database ─────────────────────────────────────────────────────────

    private static UserRepository Repository(RecordingDbConnectionFactory db)
    {
        static IOptionsSnapshot<T> Options<T>(T value) where T : class => TestHelpers.CreateOptions(value);
        return new UserRepository(db, Options(new PasswordSettings()), Mock.Of<IIdentifierHasher>(),
            Options(new AccountDeletionSettings()), Mock.Of<IPerUserCryptoService>(), Mock.Of<IOtpHasher>());
    }

    [Fact]
    public async Task TheMove_WritesTheTypeAndTheStamps_AndSaysWhetherItChangedTheRow()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        (await Repository(db).SetAccountTypeAsync(Guid.NewGuid(), AccountType.Team, Administrator, CancellationToken.None)).Should().BeTrue();

        var sql = db.LastCommand!.CommandText;
        Regex.Matches(sql, @"\[(\w+)\] = ").Select(m => m.Groups[1].Value).Should().Equal("AccountType", "ModifiedAt", "ModifiedBy", "Id");
        sql.Should().Contain("AND [AccountType] <> @AccountType", "a second identical move changes nothing");
        db.LastCommand.Parameters["AccountType"].Should().Be(1);
        (await Repository(new RecordingDbConnectionFactory(affectedRows: 0))
            .SetAccountTypeAsync(Guid.NewGuid(), AccountType.Team, Administrator, CancellationToken.None)).Should().BeFalse();
    }

    /// <summary>
    /// A profile or an avatar is saved from an earlier read of the row: writing the type there would
    /// put back what an administrator changed in between.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the column added to UpdateAsync.</remarks>
    [Fact]
    public async Task SavingTheWholeRow_LeavesTheTypeAlone_AndCreatingItWritesIt()
    {
        var saved = new RecordingDbConnectionFactory(affectedRows: 1);
        await Repository(saved).UpdateAsync(TestHelpers.CreateUser(accountType: AccountType.Team), CancellationToken.None);
        saved.Commands.Should().Contain(c => c.CommandText.Contains("UPDATE [dbo].[Users]"))
            .And.NotContain(c => c.CommandText.Contains("AccountType"));

        var created = new RecordingDbConnectionFactory(affectedRows: 1);
        await Repository(created).CreateAsync(
            User.Create("a@one.example", "hash", "A", "B", Administrator, accountType: AccountType.Team), CancellationToken.None);
        created.Commands.Single(c => c.CommandText.Contains("INSERT INTO [dbo].[Users]")).Parameters["AccountType"].Should().Be(1);
    }

    /// <summary>Every read that builds the account reads its type, or a moved account would come back as something else.</summary>
    [Fact]
    public void EveryReadOfAnAccount_ReadsItsType()
    {
        var solution = ApiSourceScan.SolutionDirectory();
        var reads = Directory.GetFiles(Path.Combine(solution, "Auth_DB", "dbo", "StoredProcedures", "Users"), "sp_GetUserBy*.sql")
            .Append(Path.Combine(solution, "Auth.Infrastructure", "Persistence", "UserRepository.cs"))
            .Select(File.ReadAllText)
            .SelectMany(source => Regex.Matches(source, @"\[MustChangePassword\],\s+\[(\w+)\]").Select(m => m.Groups[1].Value))
            .ToList();

        // The insert names the picture next; every other place is a read.
        reads.Where(next => next != "ProfileImageUrl").Should().HaveCount(6).And.OnlyContain(next => next == "AccountType");
    }

    /// <summary>The console decides from it which tab an account is in and where it may be moved.</summary>
    /// <remarks>
    /// Deliberate breaks, verified red: one answer that leaves the type out; one that carries the stored type
    /// although it read the permissions.
    /// </remarks>
    [Fact]
    public void EveryAnswerThatCarriesAnAccount_CarriesTheListItIsIn()
    {
        var stored = new Dictionary<string, string>
        {
            ["CreateUserCommandHandler.cs"] = "an account made just now holds nothing",
            ["UpdateProfileCommandHandler.cs"] = "the person's own save: it reads no permission, and no page reads the list from it",
        };
        var answers = Directory.GetFiles(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth.Application", "Features"), "*.cs", SearchOption.AllDirectories)
            .Where(file => File.ReadAllText(file).Contains("new UserDto", StringComparison.Ordinal))
            .ToDictionary(file => Path.GetFileName(file), File.ReadAllText);

        answers.Should().HaveCountGreaterThanOrEqualTo(5).And.ContainKeys(stored.Keys);
        foreach (var (file, source) in answers)
        {
            source.Should().Contain(
                stored.ContainsKey(file)
                    ? "AccountType = user.AccountType,"
                    : "AccountType = user.ListedAs(holdsPlatformAuthority: permissions.Count > 0),",
                file);
        }
    }

    // ── Sorting the accounts that exist ──────────────────────────────────────

    private static string UpgradeScript() => Regex.Replace(Regex.Replace(
        File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Scripts", "Upgrades", "2026-12-21_ClassifyAccountTypes.sql")),
        @"--[^\n]*", " "), @"\s+", " ");

    /// <summary>
    /// Its behaviour was run on throwaway databases; this pins what that rests on.
    /// </summary>
    /// <remarks>
    /// Deliberate breaks, verified red: the guard dropped (every publish would undo the moves made by
    /// hand); a role counted without a permission.
    /// </remarks>
    [Fact]
    public void TheUpgrade_RunsOnce_AfterTheAssignmentsHaveTheirScope_AndCountsPermissionsNotRoles()
    {
        var sql = UpgradeScript();
        sql.Should().Contain("IF NOT EXISTS (SELECT 1 FROM [dbo].[Users] WHERE [AccountType] = 1) BEGIN UPDATE u SET [AccountType] = 1");
        sql.Should().Contain("WHERE u.[CreatedBy] <> '00000000-0000-0000-0000-000000000000' OR EXISTS (");
        sql.Should().Contain("INNER JOIN [dbo].[RolePermissions] rp ON rp.[RoleId] = r.[Id]");
        sql.Should().Contain("AND ur.[ApplicationId] IS NULL AND r.[ApplicationId] IS NULL").And.Contain("AND up.[ApplicationId] IS NULL");

        var post = File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "PostDeployment", "Script.PostDeployment.sql"));
        var scoped = post.IndexOf(@":r ..\Scripts\Upgrades\2026-10-24_ScopeApplicationOwnedRoleAssignments.sql", StringComparison.Ordinal);
        var seeded = post.IndexOf(@":r ..\Scripts\SeedData\18_PlatformPermissions.sql", StringComparison.Ordinal);
        post.IndexOf(@":r ..\Scripts\Upgrades\2026-12-21_ClassifyAccountTypes.sql", StringComparison.Ordinal)
            .Should().BeGreaterThan(scoped).And.BeGreaterThan(seeded);
    }
}
