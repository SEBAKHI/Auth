using Auth.Application.Features.Applications.DelegationActors;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Access;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.ApplicationManagement.Delegation;

/// <summary>
/// OI-293 Part 2, U3 and U4: opening and closing an application to an actor application, and the
/// list behind the switches. The stores are mocks; which applications are actor applications is the
/// repository's SQL (<see cref="ApplicationDelegationGrantRepositorySqlTests"/>).
/// </summary>
public class ApplicationDelegationHandlerTests
{
    private readonly Application _target = TestHelpers.CreateApplication(code: "CRM", name: "CRM");
    private readonly Guid _actorId = Guid.NewGuid();
    private readonly Guid _admin = Guid.NewGuid();
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IApplicationDelegationGrantRepository> _grants = new();
    private readonly Mock<IPublisher> _publisher = new();
    private ApplicationDelegationGrant? _added;

    public ApplicationDelegationHandlerTests()
    {
        _applications.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => id == _target.Id ? _target : null);
        _grants.Setup(r => r.FindActorCodeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => id == _actorId ? "ASSISTANT" : null);
        _grants.Setup(r => r.TryAddAsync(It.IsAny<ApplicationDelegationGrant>(), It.IsAny<CancellationToken>()))
            .Callback<ApplicationDelegationGrant, CancellationToken>((grant, _) => _added = grant)
            .ReturnsAsync(true);
        _grants.Setup(r => r.TryRemoveAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
    }

    private Task<ErrorOr<Success>> OpenAsync(Guid? actorId = null, Guid? targetId = null, CancellationToken cancellationToken = default) =>
        new OpenApplicationDelegationCommandHandler(
                _applications.Object, _grants.Object, _publisher.Object, TimeProvider.System,
                NullLogger<OpenApplicationDelegationCommandHandler>.Instance)
            .Handle(new OpenApplicationDelegationCommand(targetId ?? _target.Id, actorId ?? _actorId) { OpenedBy = _admin }, cancellationToken);

    private Task<ErrorOr<Success>> CloseAsync(Guid? actorId = null, Guid? targetId = null) =>
        new CloseApplicationDelegationCommandHandler(
                _applications.Object, _grants.Object, _publisher.Object, TimeProvider.System,
                NullLogger<CloseApplicationDelegationCommandHandler>.Instance)
            .Handle(new CloseApplicationDelegationCommand(targetId ?? _target.Id, actorId ?? _actorId) { ClosedBy = _admin }, CancellationToken.None);

    private void NothingWasWritten()
    {
        _grants.Verify(r => r.TryAddAsync(It.IsAny<ApplicationDelegationGrant>(), It.IsAny<CancellationToken>()), Times.Never);
        _publisher.VerifyNoOtherCalls();
    }

    // --- open ---

    [Fact]
    public async Task Open_AnActorApplication_StoresThePair_AndAnnouncesItOnce()
    {
        using var cancellation = new CancellationTokenSource();
        CancellationToken publishToken = default;
        _publisher.Setup(p => p.Publish(It.IsAny<ApplicationDelegationOpenedEvent>(), It.IsAny<CancellationToken>()))
            .Callback<ApplicationDelegationOpenedEvent, CancellationToken>((_, ct) => publishToken = ct)
            .Returns(Task.CompletedTask);

        var result = await OpenAsync(cancellationToken: cancellation.Token);

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
        _added!.TargetApplicationId.Should().Be(_target.Id);
        _added.ActorApplicationId.Should().Be(_actorId);
        _added.CreatedBy.Should().Be(_admin);
        _added.CreatedAt.Kind.Should().Be(DateTimeKind.Utc);
        _publisher.Verify(p => p.Publish(
            It.Is<ApplicationDelegationOpenedEvent>(e =>
                e.TargetApplicationId == _target.Id && e.TargetApplicationCode == "CRM"
                && e.ActorApplicationId == _actorId && e.ActorApplicationCode == "ASSISTANT"
                && e.TriggeredBy == _admin && e.EventId != Guid.Empty),
            It.IsAny<CancellationToken>()), Times.Once);
        publishToken.CanBeCanceled.Should().BeFalse("the pair is stored; the client cannot cancel its audit");
        _grants.Verify(r => r.FindActorCodeAsync(_actorId, cancellation.Token), Times.Once);
        _grants.Verify(r => r.TryAddAsync(It.IsAny<ApplicationDelegationGrant>(), cancellation.Token), Times.Once);
    }

    [Fact]
    public async Task Open_AnAlreadyOpenPair_Succeeds_AndAnnouncesNothing()
    {
        _grants.Setup(r => r.TryAddAsync(It.IsAny<ApplicationDelegationGrant>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await OpenAsync();

        result.IsError.Should().BeFalse();
        _publisher.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Open_TheTargetItself_IsDelegationActorInvalid()
    {
        var result = await OpenAsync(actorId: _target.Id);

        result.FirstError.Code.Should().Be(ApplicationErrors.DelegationActorInvalid.Code);
        result.FirstError.Type.Should().Be(ErrorType.Validation);
        NothingWasWritten();
    }

    [Fact]
    public async Task Open_AnApplicationThatIsNoActor_IsDelegationActorInvalid()
    {
        // Missing, inactive, deleted, without a delegation key, or with a revoked one only: the
        // repository answers null for each (its SQL is pinned in the SQL tests), and every case
        // gets the same code, so the answer does not tell which applications exist.
        var result = await OpenAsync(actorId: Guid.NewGuid());

        result.FirstError.Code.Should().Be(ApplicationErrors.DelegationActorInvalid.Code);
        NothingWasWritten();
    }

    [Fact]
    public async Task Open_ATargetWithAReauthenticationWindow_IsBlocked_WithConflict()
    {
        _target.LoadReauthenticationMaxAge(15);

        var result = await OpenAsync();

        result.FirstError.Code.Should().Be(ApplicationErrors.DelegationBlockedByReauthenticationWindow.Code);
        result.FirstError.Type.Should().Be(ErrorType.Conflict, "published as 409");
        NothingWasWritten();
    }

    [Fact]
    public async Task Open_AMissingTarget_IsNotFound()
    {
        var result = await OpenAsync(targetId: Guid.NewGuid());

        result.FirstError.Code.Should().Be("Application.NotFound");
        NothingWasWritten();
    }

    [Fact]
    public void OpenValidator_RefusesEmptyIds_WithPublishedCodes()
    {
        var validator = new OpenApplicationDelegationCommandValidator();

        validator.Validate(new OpenApplicationDelegationCommand(Guid.Empty, _actorId)).Errors
            .Select(e => e.ErrorCode).Should().Equal(ApplicationErrors.IdRequired.Code);
        validator.Validate(new OpenApplicationDelegationCommand(_target.Id, Guid.Empty)).Errors
            .Select(e => e.ErrorCode).Should().Equal(ApplicationErrors.DelegationActorInvalid.Code);
        validator.Validate(new OpenApplicationDelegationCommand(_target.Id, _actorId)).IsValid.Should().BeTrue();
    }

    // --- close ---

    [Fact]
    public async Task Close_AnOpenPair_RemovesIt_AndAnnouncesItOnce()
    {
        var actor = TestHelpers.CreateApplication(id: _actorId, code: "ASSISTANT");
        _applications.Setup(r => r.GetByIdIncludingDeletedAsync(_actorId, It.IsAny<CancellationToken>())).ReturnsAsync(actor);

        var result = await CloseAsync();

        result.IsError.Should().BeFalse();
        _grants.Verify(r => r.TryRemoveAsync(_target.Id, _actorId, It.IsAny<CancellationToken>()), Times.Once);
        _publisher.Verify(p => p.Publish(
            It.Is<ApplicationDelegationClosedEvent>(e =>
                e.TargetApplicationId == _target.Id && e.ActorApplicationId == _actorId
                && e.ActorApplicationCode == "ASSISTANT" && e.TriggeredBy == _admin),
            CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task Close_AClosedPair_Succeeds_AndAnnouncesNothing()
    {
        _grants.Setup(r => r.TryRemoveAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await CloseAsync();

        result.IsError.Should().BeFalse();
        _publisher.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Close_AnActorThatLostItsKeyOrWasDeleted_IsNeverRefused()
    {
        // The close never asks whether the actor can still act: no actor lookup, no refusal.
        // A deleted actor's row is found including deleted ones; a vanished one gives no code.
        var result = await CloseAsync();

        result.IsError.Should().BeFalse();
        _grants.Verify(r => r.FindActorCodeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _publisher.Verify(p => p.Publish(
            It.Is<ApplicationDelegationClosedEvent>(e => e.ActorApplicationCode == null), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Close_OnATargetWithAReauthenticationWindow_IsAllowed()
    {
        _target.LoadReauthenticationMaxAge(15);

        (await CloseAsync()).IsError.Should().BeFalse("a switch can always be turned off");
    }

    [Fact]
    public async Task Close_AMissingTarget_IsNotFound()
    {
        (await CloseAsync(targetId: Guid.NewGuid())).FirstError.Code.Should().Be("Application.NotFound");
        _grants.Verify(r => r.TryRemoveAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void CloseValidator_ChecksTheTargetOnly()
    {
        var validator = new CloseApplicationDelegationCommandValidator();

        validator.Validate(new CloseApplicationDelegationCommand(Guid.Empty, _actorId)).Errors
            .Select(e => e.ErrorCode).Should().Equal(ApplicationErrors.IdRequired.Code);
        validator.Validate(new CloseApplicationDelegationCommand(_target.Id, Guid.Empty)).IsValid
            .Should().BeTrue("closing is never refused over its actor");
    }

    // --- list ---

    [Fact]
    public async Task List_MapsEveryRow_OpenOrNot_ActorOrNot()
    {
        var closedActor = Guid.NewGuid();
        var formerActor = Guid.NewGuid();
        _grants.Setup(r => r.ListActorsAsync(_target.Id, It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new DelegationActorRow { ApplicationId = _actorId, Code = "ASSISTANT", Name = "Assistant", IsOpen = true, IsActor = true },
            new DelegationActorRow { ApplicationId = closedActor, Code = "HELPER", Name = "Helper", IsOpen = false, IsActor = true },
            new DelegationActorRow { ApplicationId = formerActor, Code = "OLD", Name = "Old", IsOpen = true, IsActor = false },
        ]);

        var result = await new GetDelegationActorsQueryHandler(_applications.Object, _grants.Object)
            .Handle(new GetDelegationActorsQuery(_target.Id), CancellationToken.None);

        result.Value.Select(a => (a.ApplicationId, a.Code, a.Name, a.IsOpen, a.IsActor)).Should().Equal(
            (_actorId, "ASSISTANT", "Assistant", true, true),
            (closedActor, "HELPER", "Helper", false, true),
            (formerActor, "OLD", "Old", true, false));
    }

    [Fact]
    public async Task List_OfAMissingTarget_IsNotFound()
    {
        var result = await new GetDelegationActorsQueryHandler(_applications.Object, _grants.Object)
            .Handle(new GetDelegationActorsQuery(Guid.NewGuid()), CancellationToken.None);

        result.FirstError.Code.Should().Be("Application.NotFound");
        _grants.Verify(r => r.ListActorsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // --- the entity ---

    [Fact]
    public void Create_RefusesASelfPairAndEmptyIds()
    {
        ApplicationDelegationGrant.Create(_target.Id, _target.Id, _admin, DateTime.UtcNow).FirstError.Code
            .Should().Be(ApplicationErrors.DelegationActorInvalid.Code);
        ApplicationDelegationGrant.Create(_target.Id, Guid.Empty, _admin, DateTime.UtcNow).FirstError.Code
            .Should().Be(ApplicationErrors.DelegationActorInvalid.Code);
        ApplicationDelegationGrant.Create(Guid.Empty, _actorId, _admin, DateTime.UtcNow).FirstError.Code
            .Should().Be(ApplicationErrors.IdRequired.Code);
        ApplicationDelegationGrant.Create(_target.Id, _actorId, Guid.Empty, DateTime.UtcNow).Value.CreatedBy
            .Should().BeNull("an unknown administrator is stored as unknown, never as an empty id");
    }

    [Fact]
    public void EnsureCanBeOpenedToDelegation_FollowsTheReauthenticationWindow()
    {
        _target.EnsureCanBeOpenedToDelegation().IsError.Should().BeFalse();
        _target.LoadReauthenticationMaxAge(5);
        _target.EnsureCanBeOpenedToDelegation().FirstError.Should().Be(ApplicationErrors.DelegationBlockedByReauthenticationWindow);
    }
}
