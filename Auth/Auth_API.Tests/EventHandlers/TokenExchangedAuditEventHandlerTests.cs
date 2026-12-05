using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Modules.AuditLog;
using Auth_API.Modules.AuditLog.EventHandlers;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using AuditLogEntity = Auth.Domain.Entities.AuditLog;

namespace Auth_API.Tests.EventHandlers;

/// <summary>
/// OI-293 Part 3: the token-exchange audit keeps the first exchange of each session into each
/// application (plan §4 item 3), through a record bounded in size and age; its handler never
/// throws, and a row it failed to write is written at the next exchange.
/// </summary>
public sealed class TokenExchangedAuditEventHandlerTests
{
    private readonly Mock<IAuditLogRepository> _auditLogs = new();
    private readonly List<AuditLogEntity> _written = [];
    private readonly AdjustableTimeProvider _clock = new();
    private readonly TokenExchangeAuditRecord _record;

    public TokenExchangedAuditEventHandlerTests()
    {
        _record = new TokenExchangeAuditRecord(_clock);
        _auditLogs
            .Setup(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>()))
            .Callback<AuditLogEntity, CancellationToken>((log, _) => _written.Add(log))
            .Returns(Task.CompletedTask);
    }

    private TokenExchangedAuditEventHandler Handler() =>
        new(_auditLogs.Object, _record, NullLogger<TokenExchangedAuditEventHandler>.Instance);

    private static TokenExchangedEvent Exchanged(Guid? sessionId = null, Guid? targetId = null) => new(
        Guid.NewGuid(), Guid.NewGuid(), sessionId ?? Guid.NewGuid(), Guid.NewGuid(), "MCP",
        targetId ?? Guid.NewGuid(), "CRM", "203.0.113.7", DateTimeOffset.UtcNow);

    [Fact]
    public async Task Handle_TheFirstExchange_WritesOneRow_UnderThePersonTheTargetAndTheSession()
    {
        var exchanged = Exchanged();

        await Handler().Handle(exchanged, CancellationToken.None);

        var row = _written.Should().ContainSingle().Subject;
        row.Action.Should().Be(AuditActions.TokenExchanged);
        row.ActionType.Should().Be(AuditActionTypes.Authentication);
        row.UserId.Should().Be(exchanged.UserId);
        row.PerformedBy.Should().Be(exchanged.UserId);
        row.ApplicationId.Should().Be(exchanged.TargetApplicationId);
        row.SessionId.Should().Be(exchanged.SessionId);
        row.IpAddress.Should().Be("203.0.113.7");
        var details = JsonDocument.Parse(row.AdditionalData!).RootElement;
        details.GetProperty("actorApplicationId").GetGuid().Should().Be(exchanged.ActorApplicationId);
        details.GetProperty("actorApplicationCode").GetString().Should().Be("MCP");
        details.GetProperty("applicationCode").GetString().Should().Be("CRM");
    }

    [Fact]
    public async Task Handle_LaterExchangesOfTheSameSessionAndTarget_WriteNothing()
    {
        var session = Guid.NewGuid();
        var target = Guid.NewGuid();

        for (var i = 0; i < 5; i++)
        {
            await Handler().Handle(Exchanged(session, target), CancellationToken.None);
        }

        _written.Should().ContainSingle();
    }

    [Fact]
    public async Task Handle_AnotherTargetOrAnotherSession_IsAFirstExchange()
    {
        var session = Guid.NewGuid();
        var target = Guid.NewGuid();

        await Handler().Handle(Exchanged(session, target), CancellationToken.None);
        await Handler().Handle(Exchanged(session, Guid.NewGuid()), CancellationToken.None);
        await Handler().Handle(Exchanged(Guid.NewGuid(), target), CancellationToken.None);

        _written.Should().HaveCount(3);
    }

    [Fact]
    public async Task Handle_WhenTheRowCannotBeWritten_LogsAndDoesNotThrow_AndTheNextExchangeWritesIt()
    {
        var session = Guid.NewGuid();
        var target = Guid.NewGuid();
        _auditLogs
            .SetupSequence(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database unavailable"))
            .Returns(Task.CompletedTask);

        var first = () => Handler().Handle(Exchanged(session, target), CancellationToken.None);
        await first.Should().NotThrowAsync("a handler never throws: the token is already issued");
        await Handler().Handle(Exchanged(session, target), CancellationToken.None);

        _auditLogs.Verify(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>()), Times.Exactly(2),
            "the pair was forgotten, so its next exchange writes the row");
    }

    [Fact]
    public async Task Handle_AfterThePairAgedOut_AuditsAgain()
    {
        var session = Guid.NewGuid();
        var target = Guid.NewGuid();
        await Handler().Handle(Exchanged(session, target), CancellationToken.None);

        _clock.Advance(TokenExchangeAuditRecord.KeptFor);
        await Handler().Handle(Exchanged(session, target), CancellationToken.None);

        _written.Should().HaveCount(2);
    }

    [Fact]
    public void ShouldAudit_WhenTheRecordIsFull_AuditsEveryExchange_AndRemembersNoMore()
    {
        for (var i = 0; i < TokenExchangeAuditRecord.MaxEntries; i++)
        {
            _record.ShouldAudit(Guid.NewGuid(), Guid.NewGuid()).Should().BeTrue();
        }

        var session = Guid.NewGuid();
        var target = Guid.NewGuid();
        _record.ShouldAudit(session, target).Should().BeTrue("a full record never drops a first exchange");
        _record.ShouldAudit(session, target).Should().BeTrue("and audits it again rather than make room");
    }

    [Fact]
    public void ShouldAudit_WhenTheRecordIsFull_MakesRoomFromAgedEntries()
    {
        for (var i = 0; i < TokenExchangeAuditRecord.MaxEntries; i++)
        {
            _record.ShouldAudit(Guid.NewGuid(), Guid.NewGuid());
        }

        _clock.Advance(TokenExchangeAuditRecord.KeptFor);
        var session = Guid.NewGuid();
        var target = Guid.NewGuid();

        _record.ShouldAudit(session, target).Should().BeTrue();
        _record.ShouldAudit(session, target).Should().BeFalse("the aged entries were swept, so this pair is remembered");
    }
}
