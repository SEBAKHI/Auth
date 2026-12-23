using System.Reflection;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Auth.Application.DTOs;
using Auth.Application.Features.Users.ListViews;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Infrastructure.Persistence;
using Auth_API.Authorization;
using Auth_API.Common.HealthChecks;
using Auth_API.Modules.UserManagement.Contracts;
using Auth_API.Modules.UserManagement.Controllers;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Auth_API.Tests.Users;

/// <summary>
/// The saved views of the Users page: whose they are, who may change and delete them, and what
/// the database is asked for.
/// </summary>
public class UserListViewTests
{
    private const string Filters = "status=Active&type=Staff&sort=createdAt.desc";
    private const string Columns = "{\"order\":[\"email\"]}";

    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private readonly Guid _me = Guid.NewGuid();
    private readonly Guid _colleague = Guid.NewGuid();
    private readonly Mock<IUserListViewRepository> _views = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly FixedTimeProvider _time = new(Now);

    private static UserListView Stored(Guid? owner, string name = "Staff", bool shared = false) =>
        new(Guid.NewGuid(), owner, name, Filters, Columns, shared, Now.UtcDateTime, null);

    // --- the entity ---

    [Fact]
    public void Create_KeepsWhatItWasGiven_WithTheNameTrimmed()
    {
        var view = UserListView.Create(_me, "  Staff  ", Filters, Columns, isShared: true, Now.UtcDateTime).Value;

        view.OwnerId.Should().Be(_me);
        view.Name.Should().Be("Staff");
        view.Query.Should().Be(Filters);
        view.Layout.Should().Be(Columns);
        view.IsShared.Should().BeTrue();
        view.CreatedAt.Should().Be(Now.UtcDateTime);
        view.ModifiedAt.Should().BeNull();
    }

    [Fact]
    public void Create_WithoutFilters_IsAViewOfTheWholeList()
    {
        UserListView.Create(_me, "Everybody", string.Empty, "{}", isShared: false, Now.UtcDateTime)
            .IsError.Should().BeFalse("a view may be saved for its columns alone");
    }

    public static TheoryData<string?, string?, string?, string> Refused => new()
    {
        { " ", Filters, Columns, "UserListView.NameRequired" },
        { null, Filters, Columns, "UserListView.NameRequired" },
        { new string('n', 81), Filters, Columns, "UserListView.NameTooLong" },
        { "Staff", null, Columns, "UserListView.QueryInvalid" },
        { "Staff", new string('q', 1001), Columns, "UserListView.QueryInvalid" },
        { "Staff", "status=Active#fragment", Columns, "UserListView.QueryInvalid" },
        { "Staff", "/other?status=Active", Columns, "UserListView.QueryInvalid" },
        { "Staff", "name=<script>", Columns, "UserListView.QueryInvalid" },
        { "Staff", "status=Active\n", Columns, "UserListView.QueryInvalid" },
        { "Staff", Filters, null, "UserListView.LayoutInvalid" },
        { "Staff", Filters, "not json", "UserListView.LayoutInvalid" },
        { "Staff", Filters, "[]", "UserListView.LayoutInvalid" },
        { "Staff", Filters, "{\"a\":\"" + new string('x', 4000) + "\"}", "UserListView.LayoutInvalid" },
    };

    /// <summary>The entity and both validators refuse the same values, under the same codes.</summary>
    [Theory]
    [MemberData(nameof(Refused))]
    public void WhatDoesNotFit_IsRefused_ByTheEntityAndByBothRequests(
        string? name, string? query, string? layout, string code)
    {
        var view = Stored(_me);

        UserListView.Create(_me, name!, query!, layout!, false, Now.UtcDateTime).FirstError.Code.Should().Be(code);
        view.Change(_me, name!, query!, layout!, false, Now.UtcDateTime).FirstError.Code.Should().Be(code);
        view.Name.Should().Be("Staff");
        view.ModifiedAt.Should().BeNull("a refused change changes nothing");

        new CreateUserListViewCommandValidator()
            .Validate(new CreateUserListViewCommand(_me, name!, query!, layout!, false))
            .Errors.Should().ContainSingle().Which.ErrorCode.Should().Be(code);
        new UpdateUserListViewCommandValidator()
            .Validate(new UpdateUserListViewCommand(view.Id, _me, name!, query!, layout!, false))
            .Errors.Should().ContainSingle().Which.ErrorCode.Should().Be(code);
    }

    [Fact]
    public void TheLimits_AreTheColumnsOnes()
    {
        var sql = TableSql();

        sql.Should().Contain($"[Name] NVARCHAR({UserListView.MaxNameLength}) NOT NULL");
        sql.Should().Contain($"[Query] NVARCHAR({UserListView.MaxQueryLength}) NOT NULL");
        sql.Should().Contain($"[Layout] NVARCHAR({UserListView.MaxLayoutLength}) NOT NULL");
    }

    [Fact]
    public void ViewsNeverStopTheDeletionOfTheirOwner_EvenByAnApiOlderThanTheTable() =>
        TableSql().Should().Contain("REFERENCES [dbo].[Users]([Id]) ON DELETE CASCADE");

    // --- the handlers ---

    [Fact]
    public async Task Get_SaysWhichAreTheReaders_AndWhoSavedTheOthers()
    {
        var mine = Stored(_me, "Mine");
        var theirs = Stored(_colleague, "Theirs", shared: true);
        var ownerless = Stored(null, "Left behind", shared: true);
        _views.Setup(r => r.GetVisibleToAsync(_me, It.IsAny<CancellationToken>())).ReturnsAsync([mine, theirs, ownerless]);
        var colleague = TestHelpers.CreateUser(_colleague, firstName: "Layla", lastName: "Haddad");
        _users.Setup(r => r.GetByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<Guid> ids, CancellationToken _) =>
                new[] { colleague, TestHelpers.CreateUser(_me, firstName: "Me", lastName: "Myself") }.Where(user => ids.Contains(user.Id)).ToList());

        var result = await new GetUserListViewsQueryHandler(_views.Object, _users.Object)
            .Handle(new GetUserListViewsQuery(_me), CancellationToken.None);

        result.Value.Select(view => (view.Name, view.IsMine, view.IsShared, view.OwnerName)).Should().Equal(
            ("Mine", true, false, null),
            ("Theirs", false, true, "Layla Haddad"),
            ("Left behind", false, true, null));
        result.Value[0].Should().Be(new UserListViewDto(mine.Id, "Mine", Filters, Columns, false, true, null));
    }

    private Task<ErrorOr<UserListViewDto>> CreateAsync() =>
        new CreateUserListViewCommandHandler(_views.Object, _time).Handle(
            new CreateUserListViewCommand(_me, "Staff", Filters, Columns, IsShared: true), CancellationToken.None);

    [Fact]
    public async Task Create_StoresTheCallersView()
    {
        UserListView? stored = null;
        _views.Setup(r => r.TryCreateAsync(It.IsAny<UserListView>(), UserListView.MaxPerOwner, It.IsAny<CancellationToken>()))
            .Callback<UserListView, int, CancellationToken>((view, _, _) => stored = view).ReturnsAsync(UserListViewCreateOutcome.Created);

        var result = await CreateAsync();

        stored!.OwnerId.Should().Be(_me);
        stored.CreatedAt.Should().Be(Now.UtcDateTime);
        result.Value.Should().Be(new UserListViewDto(stored.Id, "Staff", Filters, Columns, true, true, null));
    }

    /// <summary>A full list and a name in use are two refusals: one asks to delete a view, the other to choose a name.</summary>
    [Theory]
    [InlineData(UserListViewCreateOutcome.LimitReached, "UserListView.TooMany")]
    [InlineData(UserListViewCreateOutcome.NameTaken, "UserListView.NameTaken")]
    public async Task Create_ThatTheWriteRefuses_SaysWhy(UserListViewCreateOutcome outcome, string code)
    {
        _views.Setup(r => r.TryCreateAsync(It.IsAny<UserListView>(), UserListView.MaxPerOwner, It.IsAny<CancellationToken>()))
            .ReturnsAsync(outcome);

        (await CreateAsync()).FirstError.Code.Should().Be(code);
    }

    private Task<ErrorOr<UserListViewDto>> UpdateAsync(UserListView view) =>
        new UpdateUserListViewCommandHandler(_views.Object, _time).Handle(
            new UpdateUserListViewCommand(view.Id, _me, "Renamed", string.Empty, "{}", IsShared: true), CancellationToken.None);

    [Fact]
    public async Task Update_ReplacesEverythingTheOwnersViewHolds()
    {
        var view = Stored(_me);
        _views.Setup(r => r.GetByIdAsync(view.Id, It.IsAny<CancellationToken>())).ReturnsAsync(view);
        _views.Setup(r => r.TryUpdateAsync(view, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await UpdateAsync(view);

        result.Value.Should().Be(new UserListViewDto(view.Id, "Renamed", string.Empty, "{}", true, true, null));
        view.ModifiedAt.Should().Be(Now.UtcDateTime);
    }

    [Theory]
    [InlineData(true)]  // a colleague's shared view: seen, and still not the reader's to change
    [InlineData(false)] // left without an owner: nobody's to change
    public async Task Update_OfAViewThatIsNotTheCallers_IsNotFound_AndNothingIsStored(bool hasOwner)
    {
        var view = Stored(hasOwner ? _colleague : null, shared: true);
        _views.Setup(r => r.GetByIdAsync(view.Id, It.IsAny<CancellationToken>())).ReturnsAsync(view);

        (await UpdateAsync(view)).FirstError.Should().Be(UserListViewErrors.NotFound);

        view.Name.Should().Be("Staff");
        _views.Verify(r => r.TryUpdateAsync(It.IsAny<UserListView>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Update_OfAViewThatIsGone_IsNotFound()
    {
        (await UpdateAsync(Stored(_me))).FirstError.Should().Be(UserListViewErrors.NotFound);
    }

    [Fact]
    public async Task Update_ToANameTheCallerUses_IsRefused()
    {
        var view = Stored(_me);
        _views.Setup(r => r.GetByIdAsync(view.Id, It.IsAny<CancellationToken>())).ReturnsAsync(view);
        _views.Setup(r => r.TryUpdateAsync(view, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        (await UpdateAsync(view)).FirstError.Should().Be(UserListViewErrors.NameTaken);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Delete_AnswersNotFound_WhenNothingWasDeleted(bool deleted)
    {
        var id = Guid.NewGuid();
        _views.Setup(r => r.DeleteAsync(id, _me, true, It.IsAny<CancellationToken>())).ReturnsAsync(deleted);

        var result = await new DeleteUserListViewCommandHandler(_views.Object)
            .Handle(new DeleteUserListViewCommand(id, _me, MayDeleteShared: true), CancellationToken.None);

        result.IsError.Should().Be(!deleted);
        if (!deleted)
        {
            result.FirstError.Should().Be(UserListViewErrors.NotFound);
        }
    }

    // --- the endpoints ---

    private UserListViewsController Controller(Mock<ISender> sender, params string[] permissions) => new(sender.Object)
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim("sub", _me.ToString()), .. permissions.Select(code => new Claim(JwtClaimNames.Permissions, code))],
                    "test"))
            }
        }
    };

    [Fact]
    public void EveryAction_NeedsThePermissionThatOpensThePage()
    {
        typeof(UserListViewsController).GetCustomAttribute<RequirePermissionAttribute>()!
            .Policy.Should().EndWith(PermissionCodes.Users.Read);
    }

    [Theory]
    [InlineData(PermissionCodes.Users.Read, false)]
    [InlineData(PermissionCodes.Users.Manage, true)]
    public async Task Delete_LetsWhoeverManagesUsers_DeleteASharedView(string permission, bool mayDeleteShared)
    {
        // Strict: a loose mock answers a command nobody expected with an empty result, which reads as done.
        var sender = new Mock<ISender>(MockBehavior.Strict);
        var id = Guid.NewGuid();
        sender.Setup(s => s.Send(new DeleteUserListViewCommand(id, _me, mayDeleteShared), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<Deleted>)Result.Deleted);

        (await Controller(sender, permission).DeleteView(id, CancellationToken.None)).Should().BeOfType<NoContentResult>();
    }

    [Fact]
    public async Task CreateAndUpdate_HandOverEveryField_ForTheCaller()
    {
        var sender = new Mock<ISender>();
        var id = Guid.NewGuid();
        var dto = new UserListViewDto(id, "Staff", Filters, Columns, true, true, null);
        var request = new SaveUserListViewRequest("Staff", Filters, Columns, IsShared: true);
        sender.Setup(s => s.Send(new CreateUserListViewCommand(_me, "Staff", Filters, Columns, true), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<UserListViewDto>)dto);
        sender.Setup(s => s.Send(new UpdateUserListViewCommand(id, _me, "Staff", Filters, Columns, true), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<UserListViewDto>)dto);

        var created = await Controller(sender).CreateView(request, CancellationToken.None);
        var updated = await Controller(sender).UpdateView(id, request, CancellationToken.None);

        created.Should().BeOfType<CreatedAtActionResult>().Which.Value.Should().Be(dto);
        updated.Should().BeOfType<OkObjectResult>().Which.Value.Should().Be(dto);
    }

    // --- the database ---

    private static string Collapse(string sql) => Regex.Replace(sql, @"\s+", " ").Trim();

    private static string TableSql() =>
        Collapse(string.Join('\n', File.ReadAllText(Path.Combine(
                ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Tables", "Core", "UserListViews.sql"))
            .Split('\n')
            .Select(OrganizationCreationSchemaTests.StripLineComment)));

    [Fact]
    public async Task TheList_IsTheReadersOwnViewsAndTheSharedOnes_AndNoOther()
    {
        var database = new RecordingDbConnectionFactory(0);

        await new UserListViewRepository(database).GetVisibleToAsync(_me, CancellationToken.None);

        Collapse(database.LastCommand!.CommandText).Should().Contain("WHERE [OwnerId] = @UserId OR [IsShared] = 1 ORDER BY [Name], [Id]");
        database.LastCommand.Parameters["UserId"].Should().Be(_me);
    }

    [Fact]
    public async Task ADelete_ReachesTheCallersOwnView_OrASharedOneOnlyWhenAllowed()
    {
        var database = new RecordingDbConnectionFactory(1);
        var id = Guid.NewGuid();

        var deleted = await new UserListViewRepository(database).DeleteAsync(id, _me, mayDeleteShared: false, CancellationToken.None);

        deleted.Should().BeTrue();
        Collapse(database.LastCommand!.CommandText).Should().EndWith(
            "WHERE [Id] = @Id AND ([OwnerId] = @UserId OR (@MayDeleteShared = 1 AND [IsShared] = 1))");
        database.LastCommand.Parameters["Id"].Should().Be(id);
        database.LastCommand.Parameters["UserId"].Should().Be(_me);
        database.LastCommand.Parameters["MayDeleteShared"].Should().Be(false);
        (await new UserListViewRepository(new RecordingDbConnectionFactory(0))
            .DeleteAsync(id, _me, false, CancellationToken.None)).Should().BeFalse();
    }

    [Theory]
    [InlineData(2601)]
    [InlineData(2627)]
    public async Task ANameTheIndexRefuses_IsReportedNotThrown(int number)
    {
        var repository = new UserListViewRepository(new RecordingDbConnectionFactory(
            1, throwOn: command => command.CommandText == NamedLock.Sql ? null : SqlExceptions.WithNumber(number)));

        (await repository.TryCreateAsync(Stored(_me), 50, CancellationToken.None)).Should().Be(UserListViewCreateOutcome.NameTaken);
        (await repository.TryUpdateAsync(Stored(_me), CancellationToken.None)).Should().BeFalse();
    }

    /// <summary>
    /// The limit is counted inside the insert, over the owner's rows, under the owner's lock (OwnerLockTests):
    /// counted before it, saves at the same moment each find room and pass the limit together (OI-341).
    /// </summary>
    /// <remarks>Deliberate breaks, verified red: a plain insert, with the count asked before it; FORCESEEK taken out.</remarks>
    [Theory]
    [InlineData(1, UserListViewCreateOutcome.Created)]
    [InlineData(0, UserListViewCreateOutcome.LimitReached)]
    public async Task ACreate_CountsTheOwnersViews_InTheStatementThatWrites(int written, UserListViewCreateOutcome outcome)
    {
        var database = new RecordingDbConnectionFactory(written);

        (await new UserListViewRepository(database).TryCreateAsync(Stored(_me), 50, CancellationToken.None)).Should().Be(outcome);

        var command = database.Statements.Should().ContainSingle("nothing is asked before the write").Subject;
        Collapse(command.CommandText).Should().MatchRegex(
            @"^INSERT INTO \[dbo\]\.\[UserListViews\] .*SELECT @Id, .*WHERE \( SELECT COUNT\(\*\) FROM \[dbo\]\.\[UserListViews\] WITH \(FORCESEEK\) WHERE \[OwnerId\] = @OwnerId \) < @MaxPerOwner$");
        command.Parameters["OwnerId"].Should().Be(_me);
        command.Parameters["MaxPerOwner"].Should().Be(50);
    }

    [Fact]
    public async Task AnyOtherDatabaseFailure_IsThrown()
    {
        var repository = new UserListViewRepository(new RecordingDbConnectionFactory(1, throwOn: _ => SqlExceptions.WithNumber(547)));

        await repository.Invoking(r => r.TryCreateAsync(Stored(_me), 50, CancellationToken.None))
            .Should().ThrowAsync<Microsoft.Data.SqlClient.SqlException>();
    }

    [Fact]
    public async Task AnUpdate_WritesOnlyTheOwnersRow()
    {
        var database = new RecordingDbConnectionFactory(1);
        var view = Stored(_me, shared: true);

        (await new UserListViewRepository(database).TryUpdateAsync(view, CancellationToken.None)).Should().BeTrue();

        Collapse(database.LastCommand!.CommandText).Should().EndWith("WHERE [Id] = @Id AND [OwnerId] = @OwnerId");
        database.LastCommand.Parameters["OwnerId"].Should().Be(_me);
        database.LastCommand.Parameters["Name"].Should().Be("Staff");
        database.LastCommand.Parameters["Query"].Should().Be(Filters);
        database.LastCommand.Parameters["Layout"].Should().Be(Columns);
        database.LastCommand.Parameters["IsShared"].Should().Be(true);
    }

    [Fact]
    public void TheTable_LetsAViewOutliveItsOwner_AndKeepsOneNamePerOwner()
    {
        var sql = TableSql();

        sql.Should().Contain("[OwnerId] UNIQUEIDENTIFIER NULL");
        sql.Should().Contain("CONSTRAINT [FK_UserListViews_Users] FOREIGN KEY ([OwnerId]) REFERENCES [dbo].[Users]([Id])");
        sql.Should().Contain(
            "CREATE UNIQUE NONCLUSTERED INDEX [UX_UserListViews_OwnerName] ON [dbo].[UserListViews] ([OwnerId], [Name]) WHERE [OwnerId] IS NOT NULL",
            "two views left without an owner may carry one name: unfiltered, the second would stop the account deletion that leaves it");
        sql.Should().NotContain("DEFAULT", "every constraint is named, and there is no default to name");
        File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_DB", "Auth_DB.sqlproj"))
            .Should().Contain(@"<Build Include=""dbo\Tables\Core\UserListViews.sql"" />");
        DatabaseReadinessHealthCheck.SchemaExpectations.Should().ContainSingle(expectation =>
            expectation.Name == "UserListViews table"
            && expectation.Sql.Contains("OBJECT_ID('dbo.UserListViews', 'U') IS NOT NULL"));
    }

    [Fact]
    public void TheRepository_IsRegistered()
    {
        File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_API", "Program.cs"))
            .Should().Contain("AddScoped<IUserListViewRepository, UserListViewRepository>()",
                "a missing registration shows at no startup: every request for the views then fails with 500");
    }
}
