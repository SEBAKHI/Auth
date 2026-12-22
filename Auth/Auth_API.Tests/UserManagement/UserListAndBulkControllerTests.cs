using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using Auth.Application.Common;
using Auth.Application.DTOs;
using Auth.Application.Features.Permissions.GetPermissionUsers;
using Auth.Application.Features.Permissions.GrantPermissionToUsers;
using Auth.Application.Features.Roles.AssignRoleToUsers;
using Auth.Application.Features.Roles.GetRoleUsers;
using Auth.Application.Features.Users.CreateUsers;
using Auth.Application.Features.Users.GetUsers;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Shared.Http.ErrorContract;
using Auth_API.Authorization;
using Auth_API.Common;
using Auth_API.Modules.PermissionManagement.Controllers;
using Auth_API.Modules.RoleManagement.Controllers;
using Auth_API.Modules.UserManagement.Contracts;
using Auth_API.Modules.UserManagement.Controllers;
using Auth_API.Tests.Helpers;
using Auth_Localization.Resources.Errors;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.UserManagement;

/// <summary>
/// What the user lists' filters and the two bulk endpoints hand from the request to their commands.
/// Every filter is optional, so an action that forgot one would compile, answer 200 and list
/// everyone.
/// </summary>
public class UserListAndBulkControllerTests
{
    private readonly Guid _actor = Guid.NewGuid();
    private readonly Mock<ISender> _sender = new();

    private T WithRequest<T>(T controller, params string[] permissions) where T : ControllerBase
    {
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim("sub", _actor.ToString()), .. permissions.Select(code => new Claim(JwtClaimNames.Permissions, code))],
                    "test"))
            }
        };
        return controller;
    }

    [Fact]
    public async Task GetUsers_PassesEveryFilterToTheQuery()
    {
        GetUsersQuery? sent = null;
        _sender
            .Setup(s => s.Send(It.IsAny<GetUsersQuery>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<PagedUsersDto>>, CancellationToken>((query, _) => sent = (GetUsersQuery)query)
            .ReturnsAsync((ErrorOr<PagedUsersDto>)new PagedUsersDto());
        var ids = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray();
        var instants = Enumerable.Range(1, 4).Select(day => new DateTime(2026, 12, day, 0, 0, 0, DateTimeKind.Utc)).ToArray();

        await WithRequest(new UsersController(_sender.Object), PermissionCodes.Applications.Read, PermissionCodes.Users.Manage).GetUsers(
            includeDeleted: true,
            onlyDeleted: true,
            status: [UserStatus.Locked, UserStatus.Pending],
            roleId: ids[0],
            permissionId: ids[1],
            applicationId: ids[2],
            organizationId: ids[3],
            accountType: AccountType.Team,
            twoFactorEnabled: false,
            neverSignedIn: false,
            hasPassword: false,
            lastLoginFrom: instants[0],
            lastLoginBefore: instants[1],
            createdFrom: instants[2],
            createdBefore: instants[3],
            withoutRoleId: ids[4],
            withoutPermissionId: ids[5]);

        sent.Should().BeEquivalentTo(new GetUsersQuery
        {
            ActorId = _actor,
            IncludeDeleted = true,
            OnlyDeleted = true,
            Statuses = [UserStatus.Locked, UserStatus.Pending],
            RoleId = ids[0],
            PermissionId = ids[1],
            ApplicationId = ids[2],
            OrganizationId = ids[3],
            AccountType = AccountType.Team,
            TwoFactorEnabled = false,
            NeverSignedIn = false,
            HasPassword = false,
            LastLoginFrom = instants[0],
            LastLoginBefore = instants[1],
            CreatedFrom = instants[2],
            CreatedBefore = instants[3],
            WithoutRoleId = ids[4],
            WithoutPermissionId = ids[5]
        });
    }

    /// <summary>Both ways of asking for deleted accounts need users:manage, not only the older one.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task GetUsers_AskingForDeletedAccountsWithoutUserManagement_IsRefusedBeforeTheQuery(
        bool includeDeleted, bool onlyDeleted)
    {
        var controller = WithRequest(new UsersController(_sender.Object));
        controller.HttpContext.RequestServices = ControllerServices.Build();

        var response = await controller.GetUsers(includeDeleted: includeDeleted, onlyDeleted: onlyDeleted);

        response.Should().BeAssignableTo<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        _sender.VerifyNoOtherCalls();
    }

    /// <summary>
    /// The application filter names the people of one application, whoever only signed in to it
    /// included, which that application's own pages ask applications:read for.
    /// </summary>
    [Fact]
    public async Task GetUsers_ByApplicationWithoutReadingApplications_IsRefusedBeforeTheQuery()
    {
        var controller = WithRequest(new UsersController(_sender.Object), PermissionCodes.Users.Read);
        controller.HttpContext.RequestServices = ControllerServices.Build();

        var response = await controller.GetUsers(applicationId: Guid.NewGuid());

        response.Should().BeAssignableTo<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        _sender.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TheRolesAndThePermissionsUsers_PassTheStatusToTheirQueries()
    {
        GetRoleUsersQuery? role = null;
        GetPermissionUsersQuery? permission = null;
        _sender
            .Setup(s => s.Send(It.IsAny<GetRoleUsersQuery>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<PagedRoleUsersDto>>, CancellationToken>((query, _) => role = (GetRoleUsersQuery)query)
            .ReturnsAsync((ErrorOr<PagedRoleUsersDto>)new PagedRoleUsersDto());
        _sender
            .Setup(s => s.Send(It.IsAny<GetPermissionUsersQuery>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<PagedPermissionUsersDto>>, CancellationToken>((query, _) => permission = (GetPermissionUsersQuery)query)
            .ReturnsAsync((ErrorOr<PagedPermissionUsersDto>)new PagedPermissionUsersDto());

        await WithRequest(new RolesController(_sender.Object)).GetRoleUsers(Guid.NewGuid(), status: [UserStatus.Locked]);
        await WithRequest(new PermissionsController(_sender.Object)).GetPermissionUsers(Guid.NewGuid(), status: [UserStatus.Locked]);

        role!.Statuses.Should().Equal(UserStatus.Locked);
        permission!.Statuses.Should().Equal(UserStatus.Locked);
    }

    /// <summary>
    /// Choosing many people is no shortcut around who may give a role or a permission: the bulk
    /// endpoints ask for the codes of the one-account endpoints.
    /// </summary>
    [Theory]
    [InlineData(typeof(RolesController), nameof(RolesController.AssignRoleToUsers), nameof(UsersController.AssignRole), PermissionCodes.Users.ManageRoles)]
    [InlineData(typeof(PermissionsController), nameof(PermissionsController.GrantPermissionToUsers), nameof(UsersController.GrantPermission), PermissionCodes.Users.ManagePermissions)]
    public void TheBulkEndpoint_AsksForTheOneAccountEndpointsPermission(Type controller, string bulk, string single, string code)
    {
        Demanded(controller, bulk).Should().Be(code);
        Demanded(typeof(UsersController), single).Should().Be(code);

        static string? Demanded(Type type, string action) => type.GetMethod(action)!
            .GetCustomAttribute<RequirePermissionAttribute>()!
            .Permission;
    }

    [Fact]
    public async Task AssignRoleToUsers_AnswersHowManyAndWhoWasRefused_WithThePublishedSentence()
    {
        Guid role = Guid.NewGuid(), refused = Guid.NewGuid();
        var until = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _sender
            .Setup(s => s.Send(
                It.Is<AssignRoleToUsersCommand>(c => c.RoleId == role && c.AssignedBy == _actor && c.ExpiresAt == until && c.UserIds.Single() == refused),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<BulkAssignmentResult>)new BulkAssignmentResult(3, [new(refused, UserErrors.RoleAlreadyAssigned("Support"))]));

        var controller = WithRequest(new RolesController(_sender.Object));
        var response = await controller
            .AssignRoleToUsers(role, new BulkAssignmentRequest([refused], until), Sentences(), CancellationToken.None);

        controller.Response.Headers.ContentLanguage.ToString().Should().Be(CultureInfo.CurrentUICulture.Name,
            "the refusals carry sentences in the request's language (ADR 0001)");

        response.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeEquivalentTo(new BulkAssignmentResponse(
            3, [new(refused, "User.RoleAlreadyAssigned", "User.RoleAlreadyAssigned: Support")]));
    }

    [Fact]
    public async Task GrantPermissionToUsers_WithNoUserIdsInTheBody_LeavesTheAnswerToTheValidator()
    {
        GrantPermissionToUsersCommand? sent = null;
        _sender
            .Setup(s => s.Send(It.IsAny<GrantPermissionToUsersCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<BulkAssignmentResult>>, CancellationToken>((command, _) => sent = (GrantPermissionToUsersCommand)command)
            .ReturnsAsync((ErrorOr<BulkAssignmentResult>)new BulkAssignmentResult(0, []));

        await WithRequest(new PermissionsController(_sender.Object))
            .GrantPermissionToUsers(Guid.NewGuid(), new BulkAssignmentRequest(null), Sentences(), CancellationToken.None);

        sent!.UserIds.Should().BeEmpty();
        sent.GrantedBy.Should().Be(_actor);
    }

    /// <summary>A refusal with no catalog code is a programming error, never sent as it stands (ProblemMapping's rule).</summary>
    [Fact]
    public void ARefusalWithoutACatalogCode_IsNotSent()
    {
        var act = () => BulkAssignmentResponse.From(
            new BulkAssignmentResult(0, [new(Guid.NewGuid(), Error.Failure())]), Sentences(), new DefaultHttpContext().Response);

        act.Should().Throw<InvalidOperationException>().WithMessage("*General.Failure*");
    }

    /// <summary>A role given with the accounts is a role given: it needs the permission that gives roles.</summary>
    /// <remarks>Deliberate break, verified red: the check dropped from the manual entry.</remarks>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ABatchThatGivesARole_NeedsThePermissionThatGivesRoles(bool welcome)
    {
        var controller = WithRequest(new UsersController(_sender.Object), PermissionCodes.Users.Create);
        controller.HttpContext.RequestServices = ControllerServices.Build();
        var request = new BulkCreateUsersRequest([new NewAccountRequest("a@example.test", RoleId: Guid.NewGuid())]);

        var response = welcome
            ? await controller.CreateUsersWithWelcome(request, Sentences(), CancellationToken.None)
            : await controller.CreateUsers(request, Sentences(), CancellationToken.None);

        response.Should().BeAssignableTo<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        _sender.VerifyNoOtherCalls();
    }

    /// <summary>
    /// The welcome message keeps no password a request sends, the manual entry asks for the change at the first
    /// sign-in unless told otherwise, and each answer names the person by its place, with the published code.
    /// </summary>
    [Fact]
    public async Task TheBatches_HandTheirPeopleOn_AndNameEachRefusalByItsPlace()
    {
        CreateUsersWithWelcomeCommand? welcomed = null;
        CreateUsersCommand? typed = null;
        var answer = new BulkCreationResult(
            [new CreatedAccount(0, Guid.NewGuid(), UserErrors.RoleAlreadyAssigned("Shop"))],
            [new RefusedAccount(1, UserErrors.DuplicateEmail("b@example.test"))]);
        _sender.Setup(s => s.Send(It.IsAny<CreateUsersWithWelcomeCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<BulkCreationResult>>, CancellationToken>((command, _) => welcomed = (CreateUsersWithWelcomeCommand)command)
            .ReturnsAsync(answer);
        _sender.Setup(s => s.Send(It.IsAny<CreateUsersCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<BulkCreationResult>>, CancellationToken>((command, _) => typed = (CreateUsersCommand)command)
            .ReturnsAsync(answer);
        var controller = WithRequest(new UsersController(_sender.Object), PermissionCodes.Users.Create);
        var request = new BulkCreateUsersRequest([new NewAccountRequest("a@example.test", Password: "Sent-anyway-1!"), new NewAccountRequest("b@example.test")]);

        var response = await controller.CreateUsersWithWelcome(request, Sentences(), CancellationToken.None);
        await controller.CreateUsers(request, Sentences(), CancellationToken.None);

        welcomed!.People.Should().OnlyContain(person => person.Password == null && person.AccountType == AccountType.Team);
        welcomed.CreatedBy.Should().Be(_actor);
        typed!.RequirePasswordChange.Should().BeTrue();
        typed.People[0].Password.Should().Be("Sent-anyway-1!");
        var body = response.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeOfType<BulkCreationResponse>().Subject;
        body.Created.Should().ContainSingle().Which.RoleError!.Code.Should().Be("User.RoleAlreadyAssigned");
        body.Refused.Should().ContainSingle().Which.Should().Match<RefusedAccountResponse>(refused =>
            refused.Index == 1 && refused.Error.Code == "User.DuplicateEmail" && refused.Error.Detail!.StartsWith("User.DuplicateEmail"));
    }

    /// <summary>A localizer whose sentence for a code is the code itself, with room for one argument.</summary>
    private static ProblemText Sentences()
    {
        var localizer = new Mock<IStringLocalizer<DomainErrors>>();
        localizer.Setup(l => l[It.IsAny<string>()])
            .Returns((string code) => new LocalizedString(code, code + ": {0}"));
        return new ProblemText(localizer.Object, NullLogger<ProblemText>.Instance);
    }
}
