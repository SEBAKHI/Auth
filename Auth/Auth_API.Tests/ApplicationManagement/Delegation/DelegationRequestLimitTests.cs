using System.Data;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Auth.Application.Features.Applications.DelegationActors;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Access;
using Auth.Infrastructure.Persistence;
using Auth_API.Authorization;
using Auth_API.Modules.ApplicationManagement.Controllers;
using Auth_API.Modules.AuditLog.EventHandlers;
using Auth_API.Tests.ErrorContract;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.ApplicationManagement.Delegation;

/// <summary>
/// OI-309: a delegation pair's rate limit, the requests per minute the actor's server may send the
/// target for one person. The rule (T1), the limit a pair opens with (T11, owner decision D-309-1
/// (b)), the command that sets it (T2 at the handler), its audit row (T3), the published codes
/// (T9) and the SQL that stores and reads it (T5, T6). The endpoint over HTTP is
/// <see cref="DelegationRequestLimitEndpointTests"/>.
/// </summary>
public class DelegationRequestLimitTests
{
    private readonly Application _target = TestHelpers.CreateApplication(code: "CRM", name: "CRM");
    private readonly Guid _actorId = Guid.NewGuid();
    private readonly Guid _admin = Guid.NewGuid();
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IApplicationDelegationGrantRepository> _grants = new();
    private readonly Mock<IPublisher> _publisher = new();

    public DelegationRequestLimitTests()
    {
        _applications.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => id == _target.Id ? _target : null);
        _applications.Setup(r => r.GetByIdIncludingDeletedAsync(_actorId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateApplication(id: _actorId, code: "ASSISTANT"));
        _grants.Setup(r => r.FindActorCodeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => id == _actorId ? "ASSISTANT" : null);
    }

    // ===== T1: the rule, in the entity =====

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(60)]
    [InlineData(100_000)]
    public void CheckRequestsPerMinutePerPerson_AcceptsNoLimit_AndOneToAHundredThousand(int? limit)
    {
        var checkedLimit = ApplicationDelegationGrant.CheckRequestsPerMinutePerPerson(limit);

        checkedLimit.IsError.Should().BeFalse();
        checkedLimit.Value.Should().Be(limit);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(100_001)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void CheckRequestsPerMinutePerPerson_OutOfRange_IsDelegationRequestLimitInvalid(int limit)
    {
        var checkedLimit = ApplicationDelegationGrant.CheckRequestsPerMinutePerPerson(limit);

        checkedLimit.IsError.Should().BeTrue();
        checkedLimit.FirstError.Code.Should().Be("Application.DelegationRequestLimitInvalid");
        checkedLimit.FirstError.Type.Should().Be(ErrorType.Validation);
    }

    [Fact]
    public void TheBounds_AreOneAndTheCeilingOfEveryPerMinuteSetting()
    {
        ApplicationDelegationGrant.MinRequestsPerMinutePerPerson.Should().Be(1);
        ApplicationDelegationGrant.MaxRequestsPerMinutePerPerson.Should().Be(100_000);
    }

    // ===== T11: a pair opens at 60 (owner decision D-309-1 (b)) =====

    [Fact]
    public void Create_OpensThePairAtTheDefaultLimit_OfSixty()
    {
        ApplicationDelegationGrant.DefaultRequestsPerMinutePerPerson.Should().Be(60, "owner decision D-309-1 (b)");

        var grant = ApplicationDelegationGrant.Create(_target.Id, _actorId, _admin, DateTime.UtcNow).Value;

        grant.RequestsPerMinutePerPerson.Should().Be(ApplicationDelegationGrant.DefaultRequestsPerMinutePerPerson);
        ApplicationDelegationGrant.CheckRequestsPerMinutePerPerson(grant.RequestsPerMinutePerPerson).IsError
            .Should().BeFalse("the limit a pair opens with obeys the pair's own rule");
    }

    private Task<ErrorOr<Success>> OpenAsync() =>
        new OpenApplicationDelegationCommandHandler(
                _applications.Object, _grants.Object, _publisher.Object, TimeProvider.System,
                NullLogger<OpenApplicationDelegationCommandHandler>.Instance)
            .Handle(new OpenApplicationDelegationCommand(_target.Id, _actorId) { OpenedBy = _admin }, CancellationToken.None);

    [Fact]
    public async Task Open_StoresThePairAtSixty_AndTheOpenedEventNamesIt()
    {
        ApplicationDelegationGrant? added = null;
        _grants.Setup(r => r.TryAddAsync(It.IsAny<ApplicationDelegationGrant>(), It.IsAny<CancellationToken>()))
            .Callback<ApplicationDelegationGrant, CancellationToken>((grant, _) => added = grant)
            .ReturnsAsync(true);

        (await OpenAsync()).IsError.Should().BeFalse();

        added!.RequestsPerMinutePerPerson.Should().Be(60);
        _publisher.Verify(p => p.Publish(
            It.Is<ApplicationDelegationOpenedEvent>(e => e.RequestsPerMinutePerPerson == 60),
            CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task Open_OfAPairAlreadyOpen_WritesNothing_ChangesNoLimit_AndAnnouncesNothing()
    {
        _grants.Setup(r => r.TryAddAsync(It.IsAny<ApplicationDelegationGrant>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        (await OpenAsync()).IsError.Should().BeFalse();

        _grants.Verify(r => r.TrySetRequestLimitAsync(
            It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Never,
            "re-opening never resets a limit an administrator changed");
        _publisher.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task OpenedAuditRow_NamesTheLimitThePairOpenedWith()
    {
        var (audit, written) = Audit();

        await new ApplicationDelegationOpenedAuditEventHandler(audit.Object, NullLogger<ApplicationDelegationOpenedAuditEventHandler>.Instance)
            .Handle(new ApplicationDelegationOpenedEvent(
                Guid.NewGuid(), _target.Id, "CRM", _actorId, "ASSISTANT", 60, _admin, DateTimeOffset.UtcNow), CancellationToken.None);

        var details = JsonDocument.Parse(written()!.AdditionalData!).RootElement;
        details.GetProperty("requestsPerMinutePerPerson").ValueKind.Should().Be(JsonValueKind.Number);
        details.GetProperty("requestsPerMinutePerPerson").GetInt32().Should().Be(60);
        // What the console's audit detail shows: the limit the pair opened with, as its new value.
        JsonDocument.Parse(written()!.NewValues!).RootElement.GetProperty("requestsPerMinutePerPerson").GetInt32().Should().Be(60);
    }

    // ===== T2 at the handler: setting the limit =====

    private Task<ErrorOr<Success>> SetAsync(int? limit, Guid? targetId = null, CancellationToken cancellationToken = default) =>
        new SetDelegationRequestLimitCommandHandler(
                _applications.Object, _grants.Object, _publisher.Object, TimeProvider.System,
                NullLogger<SetDelegationRequestLimitCommandHandler>.Instance)
            .Handle(new SetDelegationRequestLimitCommand(targetId ?? _target.Id, _actorId, limit) { ChangedBy = _admin }, cancellationToken);

    private void Stored(int? before, int? after) =>
        _grants.Setup(r => r.TrySetRequestLimitAsync(_target.Id, _actorId, after, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DelegationRequestLimitChange { Before = before, After = after });

    [Fact]
    public async Task Set_ANewLimit_StoresIt_AndAnnouncesBeforeAndAfter_OnceAfterTheWrite()
    {
        using var cancellation = new CancellationTokenSource();
        var order = new List<string>();
        _grants.Setup(r => r.TrySetRequestLimitAsync(_target.Id, _actorId, 3, It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("write"))
            .ReturnsAsync(new DelegationRequestLimitChange { Before = 60, After = 3 });
        _publisher.Setup(p => p.Publish(It.IsAny<ApplicationDelegationRequestLimitChangedEvent>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("publish"))
            .Returns(Task.CompletedTask);

        var result = await SetAsync(3, cancellationToken: cancellation.Token);

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
        order.Should().Equal("write", "publish");
        _applications.Verify(r => r.GetByIdIncludingDeletedAsync(_actorId, cancellation.Token), Times.Once,
            "the read before the write takes the request's token");
        _grants.Verify(r => r.TrySetRequestLimitAsync(_target.Id, _actorId, 3, CancellationToken.None), Times.Once,
            "once reached, the write is not cancellable by the client");
        _publisher.Verify(p => p.Publish(
            It.Is<ApplicationDelegationRequestLimitChangedEvent>(e =>
                e.TargetApplicationId == _target.Id && e.TargetApplicationCode == "CRM"
                && e.ActorApplicationId == _actorId && e.ActorApplicationCode == "ASSISTANT"
                && e.RequestsPerMinutePerPersonBefore == 60 && e.RequestsPerMinutePerPersonAfter == 3
                && e.TriggeredBy == _admin && e.EventId != Guid.Empty),
            CancellationToken.None), Times.Once, "the limit is stored; the client cannot cancel its audit");
    }

    [Fact]
    public async Task Set_WhenTheClientGoesAwayAfterTheRead_TheWriteCompletes_AndIsAnnounced()
    {
        // The cancel lands after the actor's read and before the write. A write that honoured the
        // request's token could be committed by the database and still throw here, leaving a
        // stored change with no event and no audit row; this one never sees the token.
        using var cancellation = new CancellationTokenSource();
        _applications.Setup(r => r.GetByIdIncludingDeletedAsync(_actorId, It.IsAny<CancellationToken>()))
            .Callback(() => cancellation.Cancel())
            .ReturnsAsync(TestHelpers.CreateApplication(id: _actorId, code: "ASSISTANT"));
        _grants.Setup(r => r.TrySetRequestLimitAsync(_target.Id, _actorId, 3, It.Is<CancellationToken>(token => token.CanBeCanceled)))
            .ThrowsAsync(new OperationCanceledException());
        _grants.Setup(r => r.TrySetRequestLimitAsync(_target.Id, _actorId, 3, CancellationToken.None))
            .ReturnsAsync(new DelegationRequestLimitChange { Before = 60, After = 3 });

        var result = await SetAsync(3, cancellationToken: cancellation.Token);

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
        _publisher.Verify(p => p.Publish(
            It.Is<ApplicationDelegationRequestLimitChangedEvent>(e =>
                e.RequestsPerMinutePerPersonBefore == 60 && e.RequestsPerMinutePerPersonAfter == 3),
            CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task Set_WhenTheAuditReadFails_StoresNothing_SoARetryIsAnnounced()
    {
        // The actor's code is read before the write: a failed read leaves the limit unchanged, so
        // the administrator's retry changes it and is audited, never a stored change without a row.
        _applications.Setup(r => r.GetByIdIncludingDeletedAsync(_actorId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database blip"));

        var set = () => SetAsync(3);

        await set.Should().ThrowAsync<InvalidOperationException>();
        _grants.Verify(r => r.TrySetRequestLimitAsync(
            It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Never);
        _publisher.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Set_Null_RemovesTheLimit()
    {
        Stored(before: 60, after: null);

        (await SetAsync(null)).IsError.Should().BeFalse();

        _grants.Verify(r => r.TrySetRequestLimitAsync(_target.Id, _actorId, null, It.IsAny<CancellationToken>()), Times.Once);
        _publisher.Verify(p => p.Publish(
            It.Is<ApplicationDelegationRequestLimitChangedEvent>(e =>
                e.RequestsPerMinutePerPersonBefore == 60 && e.RequestsPerMinutePerPersonAfter == null),
            CancellationToken.None), Times.Once);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(null)]
    public async Task Set_TheValueAlreadyStored_Succeeds_AndAnnouncesNothing(int? limit)
    {
        Stored(before: limit, after: limit);

        (await SetAsync(limit)).IsError.Should().BeFalse();

        _publisher.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Set_OnAPairThatIsNotOpen_IsDelegationNotOpen_AndOpensNothing()
    {
        _grants.Setup(r => r.TrySetRequestLimitAsync(_target.Id, _actorId, 3, It.IsAny<CancellationToken>()))
            .ReturnsAsync((DelegationRequestLimitChange?)null);

        var result = await SetAsync(3);

        result.FirstError.Code.Should().Be("Application.DelegationNotOpen");
        result.FirstError.Type.Should().Be(ErrorType.Conflict, "published as 409");
        _grants.Verify(r => r.TryAddAsync(It.IsAny<ApplicationDelegationGrant>(), It.IsAny<CancellationToken>()), Times.Never,
            "a limit never opens a pair: a stale page cannot re-open one another administrator closed");
        _publisher.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100_001)]
    [InlineData(-5)]
    public async Task Set_OutOfRange_IsRefused_BeforeAnyWrite(int limit)
    {
        var result = await SetAsync(limit);

        result.FirstError.Code.Should().Be("Application.DelegationRequestLimitInvalid");
        _grants.Verify(r => r.TrySetRequestLimitAsync(
            It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Never);
        _publisher.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Set_OnAMissingTarget_IsNotFound_AndWritesNothing()
    {
        var result = await SetAsync(3, targetId: Guid.NewGuid());

        result.FirstError.Code.Should().Be("Application.NotFound");
        _grants.Verify(r => r.TrySetRequestLimitAsync(
            It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void SetValidator_ChecksTheTargetOnly()
    {
        var validator = new SetDelegationRequestLimitCommandValidator();

        validator.Validate(new SetDelegationRequestLimitCommand(Guid.Empty, _actorId, 3)).Errors
            .Select(e => e.ErrorCode).Should().Equal(ApplicationErrors.IdRequired.Code);
        validator.Validate(new SetDelegationRequestLimitCommand(_target.Id, _actorId, 0)).IsValid
            .Should().BeTrue("the range is the pair's own rule, checked once, in the entity");
        var unstated = validator.Validate(new SetDelegationRequestLimitCommand(_target.Id, _actorId, null) { IsLimitStated = false });
        unstated.Errors.Select(e => (e.ErrorCode, e.PropertyName)).Should().Equal(
            ("Application.DelegationRequestLimitInvalid", nameof(SetDelegationRequestLimitCommand.RequestsPerMinutePerPerson)));
        new SetDelegationRequestLimitCommand(_target.Id, _actorId, null).IsLimitStated
            .Should().BeTrue("a command built in code states the limit it carries, null included");
    }

    [Theory]
    [InlineData("{}", false, null)]
    [InlineData("""{ "requestsPerMinutePerPerson": null }""", true, null)]
    [InlineData("""{ "requestsPerMinutePerPerson": 5 }""", true, 5)]
    [InlineData("""{ "RequestsPerMinutePerPerson": 7 }""", true, 7)]
    public void TheRequest_TellsAnAbsentLimitFromAnExplicitNull(string json, bool stated, int? limit)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Auth_API.Common.ApiJsonOptions.Apply(options);

        var request = JsonSerializer.Deserialize<Auth_API.Modules.ApplicationManagement.Contracts.SetDelegationRequestLimitRequest>(json, options)!;

        request.IsRequestsPerMinutePerPersonStated.Should().Be(stated);
        request.RequestsPerMinutePerPerson.Should().Be(limit);
        JsonSerializer.Serialize(request, options).Should().NotContain("Stated", "the flag is not on the wire");
    }

    // ===== T3: the audit row =====

    private static (Mock<IAuditLogRepository> Repository, Func<AuditLog?> Written) Audit()
    {
        var audit = new Mock<IAuditLogRepository>();
        AuditLog? written = null;
        audit.Setup(r => r.CreateAsync(It.IsAny<AuditLog>(), It.IsAny<CancellationToken>()))
            .Callback<AuditLog, CancellationToken>((log, _) => written = log)
            .Returns(Task.CompletedTask);
        return (audit, () => written);
    }

    [Fact]
    public async Task ChangedAuditHandler_WritesTheCatalogueAction_WithBeforeAndAfter_AndNoLimitAsNull()
    {
        var (audit, written) = Audit();
        var changed = new ApplicationDelegationRequestLimitChangedEvent(
            Guid.NewGuid(), _target.Id, "CRM", _actorId, "ASSIST\"}, \"x\":1", null, 3, _admin, DateTimeOffset.UtcNow);

        await new ApplicationDelegationRequestLimitChangedAuditEventHandler(
                audit.Object, NullLogger<ApplicationDelegationRequestLimitChangedAuditEventHandler>.Instance)
            .Handle(changed, CancellationToken.None);

        var log = written()!;
        log.Action.Should().Be("application.delegation.request_limit.changed");
        log.Action.Should().Be(AuditActions.ApplicationDelegationRequestLimitChanged);
        log.ActionType.Should().Be(AuditActionTypes.Application);
        log.ApplicationId.Should().Be(_target.Id);
        log.PerformedBy.Should().Be(_admin);
        var details = JsonDocument.Parse(log.AdditionalData!).RootElement;
        details.GetProperty("applicationCode").GetString().Should().Be("CRM");
        details.GetProperty("actorApplicationId").GetGuid().Should().Be(_actorId);
        details.GetProperty("actorApplicationCode").GetString().Should().Be(changed.ActorApplicationCode, "a quote in the value cannot break the JSON");
        details.GetProperty("requestsPerMinutePerPersonBefore").ValueKind.Should().Be(JsonValueKind.Null, "no limit before");
        details.GetProperty("requestsPerMinutePerPersonAfter").GetInt32().Should().Be(3);
        // What the console's audit detail shows: the old and new values.
        JsonDocument.Parse(log.OldValues!).RootElement.GetProperty("requestsPerMinutePerPerson").ValueKind
            .Should().Be(JsonValueKind.Null, "no limit before");
        JsonDocument.Parse(log.NewValues!).RootElement.GetProperty("requestsPerMinutePerPerson").GetInt32().Should().Be(3);
    }

    [Fact]
    public async Task ChangedAuditHandler_ShowsAChangeFromSixtyToThree_InOldAndNewValues()
    {
        var (audit, written) = Audit();

        await new ApplicationDelegationRequestLimitChangedAuditEventHandler(
                audit.Object, NullLogger<ApplicationDelegationRequestLimitChangedAuditEventHandler>.Instance)
            .Handle(new ApplicationDelegationRequestLimitChangedEvent(
                Guid.NewGuid(), _target.Id, "CRM", _actorId, "ASSISTANT", 60, 3, _admin, DateTimeOffset.UtcNow), CancellationToken.None);

        var log = written()!;
        JsonDocument.Parse(log.OldValues!).RootElement.GetProperty("requestsPerMinutePerPerson").GetInt32().Should().Be(60);
        JsonDocument.Parse(log.NewValues!).RootElement.GetProperty("requestsPerMinutePerPerson").GetInt32().Should().Be(3);
    }

    [Fact]
    public async Task ChangedAuditHandler_LogsAFailure_AndNeverThrows()
    {
        var audit = new Mock<IAuditLogRepository>();
        audit.Setup(r => r.CreateAsync(It.IsAny<AuditLog>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database down"));

        var handle = () => new ApplicationDelegationRequestLimitChangedAuditEventHandler(
                audit.Object, NullLogger<ApplicationDelegationRequestLimitChangedAuditEventHandler>.Instance)
            .Handle(new ApplicationDelegationRequestLimitChangedEvent(
                Guid.NewGuid(), _target.Id, "CRM", _actorId, null, 60, 3, null, DateTimeOffset.UtcNow), CancellationToken.None);

        await handle.Should().NotThrowAsync("the limit is already stored; the command must not fail over its audit row");
        audit.Verify(r => r.CreateAsync(It.IsAny<AuditLog>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void TheAction_IsInTheCatalogue_FiledUnderApplication()
    {
        AuditActions.ByCode[AuditActions.ApplicationDelegationRequestLimitChanged].Should().Be(AuditActionTypes.Application);
    }

    // ===== T9: the two codes are published =====

    [Fact]
    public void TheTwoCodes_ArePublished_WithTheStatusTheirTypeMapsTo()
    {
        PublishedErrorCodes.All["Application.DelegationRequestLimitInvalid"].Status.Should().Be(400);
        PublishedErrorCodes.All["Application.DelegationRequestLimitInvalid"].Pointer.Should().Be("#/requestsPerMinutePerPerson");
        ApplicationErrors.DelegationRequestLimitInvalid.Type.Should().Be(ErrorType.Validation);
        PublishedErrorCodes.All["Application.DelegationNotOpen"].Status.Should().Be(409);
        ApplicationErrors.DelegationNotOpen.Type.Should().Be(ErrorType.Conflict);
    }

    // ===== the endpoint's declaration =====

    [Fact]
    public void SetRequestLimit_DemandsApplicationsUpdate_UnderThePair()
    {
        var action = typeof(ApplicationDelegationActorsController).GetMethod(nameof(ApplicationDelegationActorsController.SetRequestLimit))!;

        action.GetCustomAttributes<RequirePermissionAttribute>().Select(attribute => attribute.Permission)
            .Should().Equal(PermissionCodes.Applications.Update);
        action.GetCustomAttribute<HttpPutAttribute>()!.Template.Should().Be("{actorId:guid}/request-limit");
    }
}

/// <summary>
/// OI-309: the SQL that stores and reads a pair's rate limit, as the repository sends it, and the
/// column it runs on. The recording connection controls only what comes back; the statements and
/// parameters are Dapper's own.
/// </summary>
public class DelegationRequestLimitSqlTests
{
    private static readonly Guid Target = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();

    private static string Collapse(string sql) => Regex.Replace(sql, @"\s+", " ").Trim();

    [Fact]
    public void SetRequestLimit_IsOneUpdateOfTheOpenPair_ReadingBackBeforeAndAfter()
    {
        Collapse(ApplicationDelegationGrantRepository.SetRequestLimit).Should().Be(
            "UPDATE [dbo].[ApplicationDelegationGrants] SET [RequestsPerMinutePerPerson] = @RequestsPerMinutePerPerson "
            + "OUTPUT deleted.[RequestsPerMinutePerPerson] AS [Before], inserted.[RequestsPerMinutePerPerson] AS [After] "
            + "WHERE [TargetApplicationId] = @TargetApplicationId AND [ActorApplicationId] = @ActorApplicationId",
            "one statement, so the before and after are exact under a race, and it never inserts: a limit never opens a pair");
    }

    [Theory]
    [InlineData(3)]
    [InlineData(null)]
    public async Task TrySetRequestLimit_SendsThePairAndATypedLimit_AndReturnsWhatTheStatementReadBack(int? limit)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1, rowFor: _ => new { Before = (int?)60, After = limit });

        var change = await new ApplicationDelegationGrantRepository(db).TrySetRequestLimitAsync(Target, Actor, limit, CancellationToken.None);

        change.Should().Be(new DelegationRequestLimitChange { Before = 60, After = limit });
        change!.Changed.Should().BeTrue();
        var command = db.LastCommand!;
        command.Parameters["TargetApplicationId"].Should().Be(Target);
        command.Parameters["ActorApplicationId"].Should().Be(Actor);
        command.Parameters["RequestsPerMinutePerPerson"].Should().Be(limit);
        command.ParameterTypes["RequestsPerMinutePerPerson"].Should().Be(DbType.Int32, "a null is sent as an INT NULL");
        Collapse(command.CommandText).Should().Be(Collapse(ApplicationDelegationGrantRepository.SetRequestLimit));
    }

    [Fact]
    public async Task TrySetRequestLimit_WithNoOpenPair_IsNull()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0);

        (await new ApplicationDelegationGrantRepository(db).TrySetRequestLimitAsync(Target, Actor, 3, CancellationToken.None))
            .Should().BeNull();
    }

    [Fact]
    public void FindOpenPair_IsOneReadOfThePairAndItsLimit()
    {
        Collapse(ApplicationDelegationGrantRepository.FindOpenPair).Should().Be(
            "SELECT [RequestsPerMinutePerPerson] FROM [dbo].[ApplicationDelegationGrants] "
            + "WHERE [TargetApplicationId] = @TargetApplicationId AND [ActorApplicationId] = @ActorApplicationId");
    }

    [Theory]
    [InlineData(60)]
    [InlineData(null)]
    public async Task FindOpenPair_WithARow_ReturnsItsLimit_NoLimitIncluded(int? limit)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0, rowFor: _ => new { RequestsPerMinutePerPerson = limit });

        var pair = await new ApplicationDelegationGrantRepository(db).FindOpenPairAsync(Target, Actor, CancellationToken.None);

        pair.Should().NotBeNull("an open pair without a limit is still open");
        pair!.RequestsPerMinutePerPerson.Should().Be(limit);
        db.Commands.Should().ContainSingle("one statement");
        db.LastCommand!.Parameters["TargetApplicationId"].Should().Be(Target);
        db.LastCommand.Parameters["ActorApplicationId"].Should().Be(Actor);
    }

    [Fact]
    public async Task FindOpenPair_WithNoRow_IsNull()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0);

        (await new ApplicationDelegationGrantRepository(db).FindOpenPairAsync(Target, Actor, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task TryAdd_WritesTheLimitThePairOpensWith()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        await new ApplicationDelegationGrantRepository(db).TryAddAsync(
            ApplicationDelegationGrant.Create(Target, Actor, null, DateTime.UtcNow).Value, CancellationToken.None);

        db.LastCommand!.Parameters["RequestsPerMinutePerPerson"].Should().Be(60);
        db.LastCommand.ParameterTypes["RequestsPerMinutePerPerson"].Should().Be(DbType.Int32);
        Collapse(db.LastCommand.CommandText).Should().Contain(
            "([TargetApplicationId], [ActorApplicationId], [CreatedAt], [CreatedBy], [RequestsPerMinutePerPerson]) "
            + "SELECT @TargetApplicationId, @ActorApplicationId, @CreatedAt, @CreatedBy, @RequestsPerMinutePerPerson");
    }

    [Fact]
    public async Task ListActors_ReadsThePairsLimit_FromTheJoinedRow()
    {
        Collapse(ApplicationDelegationGrantRepository.ListActors).Should().Contain("g.[RequestsPerMinutePerPerson] FROM [dbo].[Applications] a",
            "a closed row has no joined pair, so its limit is NULL");
        var db = new RecordingDbConnectionFactory(affectedRows: 0, rowFor: _ => new
        {
            ApplicationId = Actor, Code = "ASSISTANT", Name = "Assistant", IsOpen = true, IsActor = true, RequestsPerMinutePerPerson = (int?)3
        });

        var rows = await new ApplicationDelegationGrantRepository(db).ListActorsAsync(Target, CancellationToken.None);

        rows.Should().ContainSingle().Which.RequestsPerMinutePerPerson.Should().Be(3);
    }

    [Fact]
    public void TheTable_HasTheLimitColumn_AsANullableIntWithoutDefaultOrCheck()
    {
        var script = string.Join(' ', File.ReadAllLines(
                ApiSourceScan.DatabaseScripts().Single(path => path.EndsWith("ApplicationDelegationGrants.sql", StringComparison.Ordinal)))
            .Where(line => !line.TrimStart().StartsWith("--", StringComparison.Ordinal)));
        var sql = Collapse(script);

        sql.Should().Contain("[CreatedBy] UNIQUEIDENTIFIER NULL, [RequestsPerMinutePerPerson] INT NULL,",
            "the last column, so a DACPAC adds it to existing rows as NULL without rebuilding the table");
        sql.Should().NotContain("DEFAULT", "existing pairs keep no limit (D-309-1 (b) reaches pairs opened after the deploy only)");
        sql.Should().NotContain("CHECK", "the API keeps the range, as for every rule of this table");
    }
}
