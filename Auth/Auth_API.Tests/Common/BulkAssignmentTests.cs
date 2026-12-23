using Auth.Application.Common;
using Auth.Application.Features.Permissions.GrantPermissionToUsers;
using Auth.Application.Features.Roles.AssignRoleToUsers;
using Auth.Application.Features.Users.AssignRole;
using Auth.Application.Features.Users.GrantUserPermission;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;

namespace Auth_API.Tests.Common;

/// <summary>
/// Giving a role or a permission to several accounts runs the one-account command for each, so
/// none of its checks can be skipped by choosing many people at once.
/// </summary>
public class BulkAssignmentTests
{
    private readonly Guid _actor = Guid.NewGuid();
    private readonly DateTime _until = DateTime.UtcNow.AddDays(30);
    private readonly Mock<ISender> _sender = new(MockBehavior.Strict);
    private readonly Mock<IRoleRepository> _roles = new();
    private readonly Mock<IPermissionRepository> _permissions = new();

    public BulkAssignmentTests() =>
        _permissions.Setup(r => r.GetUserEffectivePermissionsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(["*"]);

    [Fact]
    public async Task AssignRole_SendsTheOneAccountCommandForEachPerson_WithTheActorAndTheEnd()
    {
        var role = Known(TestHelpers.CreateRole());
        Guid[] people = [Guid.NewGuid(), Guid.NewGuid()];
        var sent = new List<AssignRoleCommand>();
        _sender
            .Setup(s => s.Send(It.IsAny<AssignRoleCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<Success>>, CancellationToken>((command, _) => sent.Add((AssignRoleCommand)command))
            .ReturnsAsync((ErrorOr<Success>)Result.Success);

        var result = await AssignRole(role.Id, people);

        result.Value.Should().BeEquivalentTo(new BulkAssignmentResult(2, []));
        sent.Should().BeEquivalentTo(people.Select(person =>
            new AssignRoleCommand(person, role.Id, _until) { AssignedBy = _actor }));
    }

    [Fact]
    public async Task AssignRole_RefusedForOnePerson_StillReachesTheOthers_AndNamesTheRefusal()
    {
        var role = Known(TestHelpers.CreateRole());
        Guid refused = Guid.NewGuid(), after = Guid.NewGuid();
        _sender
            .Setup(s => s.Send(It.Is<AssignRoleCommand>(c => c.UserId == refused), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<Success>)PermissionErrors.CannotGrantHigherPermission);
        _sender
            .Setup(s => s.Send(It.Is<AssignRoleCommand>(c => c.UserId == after), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<Success>)Result.Success);

        var result = await AssignRole(role.Id, [refused, after]);

        result.Value.SucceededCount.Should().Be(1);
        var failure = result.Value.Failures.Should().ContainSingle().Subject;
        failure.UserId.Should().Be(refused);
        failure.Error.Code.Should().Be(PermissionErrors.CannotGrantHigherPermission.Code);
    }

    [Fact]
    public async Task AssignRole_AsksOnceForAPersonNamedTwice()
    {
        var role = Known(TestHelpers.CreateRole());
        var person = Guid.NewGuid();
        _sender
            .Setup(s => s.Send(It.IsAny<AssignRoleCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<Success>)Result.Success);

        (await AssignRole(role.Id, [person, person])).Value.SucceededCount.Should().Be(1);

        _sender.Verify(s => s.Send(It.IsAny<AssignRoleCommand>(), It.IsAny<CancellationToken>()), Times.Once());
    }

    [Fact]
    public async Task ARoleOrPermissionThatDoesNotExist_IsOneAnswer_AndNobodyIsAsked()
    {
        (await AssignRole(Guid.NewGuid(), [Guid.NewGuid()])).FirstError.Type.Should().Be(ErrorType.NotFound);
        (await GrantPermission(Guid.NewGuid(), [Guid.NewGuid()])).FirstError.Type.Should().Be(ErrorType.NotFound);

        _sender.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GrantPermission_SendsTheOneAccountCommandForEachPerson_AtNoScopeOfItsOwn()
    {
        var permission = TestHelpers.CreatePermission();
        _permissions.Setup(r => r.GetByIdAsync(permission.Id, It.IsAny<CancellationToken>())).ReturnsAsync(permission);
        Guid[] people = [Guid.NewGuid(), Guid.NewGuid()];
        var sent = new List<GrantUserPermissionCommand>();
        _sender
            .Setup(s => s.Send(It.IsAny<GrantUserPermissionCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<bool>>, CancellationToken>((command, _) => sent.Add((GrantUserPermissionCommand)command))
            .ReturnsAsync((ErrorOr<bool>)true);

        var result = await GrantPermission(permission.Id, people);

        result.Value.SucceededCount.Should().Be(2);
        sent.Should().BeEquivalentTo(people.Select(person =>
            new GrantUserPermissionCommand(person, permission.Id, ApplicationId: null, ExpiresAt: _until) { GrantedBy = _actor }));
    }

    /// <summary>
    /// The one-account command writes the assignment and then its audit entry. Given the request's
    /// token, a caller that goes away between the two leaves a role nobody recorded; so the command
    /// cannot be cancelled, and the loop stops between two accounts instead. Deliberate breaks: pass
    /// the request's token on; drop the check in the loop.
    /// </summary>
    [Theory]
    [InlineData("role")]
    [InlineData("permission")]
    public async Task ACancelledRequest_StopsBetweenTwoPeople_NeverInsideOne(string kind)
    {
        var role = Known(TestHelpers.CreateRole());
        var permission = TestHelpers.CreatePermission();
        _permissions.Setup(r => r.GetByIdAsync(permission.Id, It.IsAny<CancellationToken>())).ReturnsAsync(permission);
        using var request = new CancellationTokenSource();
        var given = new List<CancellationToken>();
        _sender
            .Setup(s => s.Send(It.IsAny<AssignRoleCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<Success>>, CancellationToken>((_, token) => { given.Add(token); request.Cancel(); })
            .ReturnsAsync((ErrorOr<Success>)Result.Success);
        _sender
            .Setup(s => s.Send(It.IsAny<GrantUserPermissionCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<bool>>, CancellationToken>((_, token) => { given.Add(token); request.Cancel(); })
            .ReturnsAsync((ErrorOr<bool>)true);
        Guid[] people = [Guid.NewGuid(), Guid.NewGuid()];

        var act = () => kind == "role"
            ? new AssignRoleToUsersCommandHandler(_roles.Object, _permissions.Object, Held.GrantGuard(_permissions), GrantProofs.Given(), _sender.Object).Handle(
                new AssignRoleToUsersCommand(role.Id, people), request.Token)
            : new GrantPermissionToUsersCommandHandler(_permissions.Object, Held.GrantGuard(_permissions), GrantProofs.Given(), _sender.Object).Handle(
                new GrantPermissionToUsersCommand(permission.Id, people), request.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        given.Should().ContainSingle("the second person is not started")
            .Which.CanBeCanceled.Should().BeFalse("the first one is finished, audit entry included");
    }

    [Fact]
    public void AnEndThatHasPassed_IsRefused_InsteadOfGivingNothingAndReportingSuccess()
    {
        var past = DateTime.UtcNow.AddMinutes(-1);

        new AssignRoleToUsersCommandValidator()
            .Validate(new AssignRoleToUsersCommand(Guid.NewGuid(), [Guid.NewGuid()], past))
            .Errors.Should().ContainSingle().Which.Should().BeEquivalentTo(
                new { ErrorCode = ExpiryErrors.NotInFuture.Code, PropertyName = "ExpiresAt" });
        new GrantPermissionToUsersCommandValidator()
            .Validate(new GrantPermissionToUsersCommand(Guid.NewGuid(), [Guid.NewGuid()], past))
            .Errors.Should().ContainSingle().Which.Should().BeEquivalentTo(
                new { ErrorCode = ExpiryErrors.NotInFuture.Code, PropertyName = "ExpiresAt" });
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public void TheSelection_IsBetweenOneAndAHundredAccounts(int count, bool valid)
    {
        var people = Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToList();

        var results = new[]
        {
            new AssignRoleToUsersCommandValidator().Validate(new AssignRoleToUsersCommand(Guid.NewGuid(), people)),
            new GrantPermissionToUsersCommandValidator().Validate(new GrantPermissionToUsersCommand(Guid.NewGuid(), people)),
        };

        foreach (var result in results)
        {
            result.IsValid.Should().Be(valid);
            if (!valid)
            {
                result.Errors.Should().ContainSingle().Which.ErrorCode.Should().Be(UserErrors.BulkSelectionOutOfRange.Code);
            }
        }
    }

    private Role Known(Role role)
    {
        _roles.Setup(r => r.GetByIdAsync(role.Id, It.IsAny<CancellationToken>())).ReturnsAsync(role);
        _permissions.Setup(r => r.GetRolePermissionsAsync(role.Id, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        return role;
    }

    private Task<ErrorOr<BulkAssignmentResult>> AssignRole(Guid roleId, IReadOnlyList<Guid> people) =>
        new AssignRoleToUsersCommandHandler(_roles.Object, _permissions.Object, Held.GrantGuard(_permissions), GrantProofs.Given(), _sender.Object).Handle(
            new AssignRoleToUsersCommand(roleId, people, _until) { AssignedBy = _actor }, CancellationToken.None);

    private Task<ErrorOr<BulkAssignmentResult>> GrantPermission(Guid permissionId, IReadOnlyList<Guid> people) =>
        new GrantPermissionToUsersCommandHandler(_permissions.Object, Held.GrantGuard(_permissions), GrantProofs.Given(), _sender.Object).Handle(
            new GrantPermissionToUsersCommand(permissionId, people, _until) { GrantedBy = _actor }, CancellationToken.None);
}
