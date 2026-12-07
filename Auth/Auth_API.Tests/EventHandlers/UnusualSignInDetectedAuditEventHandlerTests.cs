using System.Text.Json;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Modules.AuditLog.EventHandlers;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.EventHandlers;

/// <summary>
/// S25 PR C (AD7, AD11, TS12, ARR-1058, ARR-0852): each unusual sign-in under <c>Notify</c>
/// leaves one <c>user.sign-in-unusual</c> row, the account as subject and as actor, whose
/// details are exactly the event id, the signals, whether the email was held and the time,
/// serialized: never a country, a network, an address, a device or an email address. A
/// failure to write it is one <c>audit.write-failed</c> Error line and never escapes.
/// </summary>
/// <remarks>
/// Deliberate breaks, each seen red: serialize the whole event into the details; let the
/// repository's exception escape.
/// </remarks>
public class UnusualSignInDetectedAuditEventHandlerTests
{
    private readonly Mock<IAuditLogRepository> _audit = new();
    private readonly CapturingLogger<UnusualSignInDetectedAuditEventHandler> _log = new();

    private static UnusualSignInDetectedEvent Event(bool emailHeld = false) => new(
        Guid.NewGuid(), Guid.NewGuid(), RiskSignals.NewCountry | RiskSignals.NewNetwork, "owner@example.com", "Jane Doe",
        "Chrome on Windows", "203.0.113.10", "Germany", "Example Telecom",
        new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc), emailHeld, Guid.NewGuid(),
        new DateTimeOffset(2026, 12, 7, 9, 0, 1, TimeSpan.Zero));

    private UnusualSignInDetectedAuditEventHandler Handler() => new(_audit.Object, _log);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handle_WritesOneSecurityRow_WithTheSignalsAndNothingOfThePlace(bool emailHeld)
    {
        AuditLog? written = null;
        _audit
            .Setup(r => r.CreateAsync(It.IsAny<AuditLog>(), It.IsAny<CancellationToken>()))
            .Callback<AuditLog, CancellationToken>((log, _) => written = log)
            .Returns(Task.CompletedTask);
        var notification = Event(emailHeld);

        await Handler().Handle(notification, CancellationToken.None);

        written.Should().NotBeNull();
        written!.Action.Should().Be(AuditActions.UserSignInUnusual).And.Be("user.sign-in-unusual");
        written.ActionType.Should().Be(AuditActionTypes.Security);
        AuditActions.ByCode[AuditActions.UserSignInUnusual].Should().Be(AuditActionTypes.Security);
        written.UserId.Should().Be(notification.UserId);
        written.PerformedBy.Should().Be(notification.TriggeredBy, "the account the sign-in proved");
        written.EntityId.Should().Be(notification.UserId);
        written.IpAddress.Should().BeNull("the row's own address column stays empty: no address in the audit (AD11)");
        written.UserAgent.Should().BeNull();

        using var details = JsonDocument.Parse(written.AdditionalData!);
        details.RootElement.EnumerateObject().Select(p => p.Name)
            .Should().Equal("eventId", "signals", "emailHeld", "occurredAt");
        details.RootElement.GetProperty("eventId").GetGuid().Should().Be(notification.EventId);
        details.RootElement.GetProperty("signals").GetString().Should().Be("NewCountry, NewNetwork");
        details.RootElement.GetProperty("emailHeld").GetBoolean().Should().Be(emailHeld);
        details.RootElement.GetProperty("occurredAt").GetDateTimeOffset().Should().Be(notification.OccurredAt);
        written.AdditionalData.Should().NotContainAny("Germany", "Example Telecom", "203.0.113.10", "owner@example.com", "Chrome");
    }

    [Fact]
    public async Task Handle_WhenTheWriteFails_LogsOnceAndDoesNotThrow()
    {
        _audit
            .Setup(r => r.CreateAsync(It.IsAny<AuditLog>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database down"));
        var notification = Event();

        var act = () => Handler().Handle(notification, CancellationToken.None);

        await act.Should().NotThrowAsync();
        var line = _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Subject;
        line.Message.Should().StartWith("audit.write-failed");
        line.Values.Should().Contain(notification.UserId.ToString());
    }

    [Fact]
    public async Task Handle_WhenItsOwnTokenIsCancelled_LetsTheCancellationThrough()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        _audit
            .Setup(r => r.CreateAsync(It.IsAny<AuditLog>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException(cts.Token));

        var act = () => Handler().Handle(Event(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _log.Entries.Should().NotContain(e => e.Level == LogLevel.Error);
    }
}
