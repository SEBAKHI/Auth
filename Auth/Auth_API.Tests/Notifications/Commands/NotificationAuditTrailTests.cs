using System.Text.Json;
using Auth.Application.Configuration;
using Auth.Application.Features.Notifications.SendTestNotification;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Modules.AuditLog.EventHandlers;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Notifications.Commands;

/// <summary>
/// OI-342: who published a layout, who deleted a template, and who sent which test message to whom, is on record. The row is written
/// after the act, so failing to write it never undoes or fails the act.
/// </summary>
/// <remarks>
/// Deliberate breaks, verified red: the test message's event not published; the caller's token given back to
/// the sending; the event published for a message that did not go out.
/// </remarks>
public class NotificationAuditTrailTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private readonly Mock<IAuditLogRepository> _audit = new();
    private readonly Mock<IPublisher> _publisher = new();
    private readonly Mock<INotificationChannel> _channel = new();
    private AuditLog? _written;

    public NotificationAuditTrailTests() =>
        _audit.Setup(r => r.CreateAsync(It.IsAny<AuditLog>(), It.IsAny<CancellationToken>()))
            .Callback<AuditLog, CancellationToken>((log, _) => _written = log)
            .Returns(Task.CompletedTask);

    [Fact]
    public async Task APublishedLayout_LeavesARow_NamingWhoAndWhich()
    {
        var published = new NotificationLayoutPublishedEvent(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), NotificationChannelType.Email, "Billing mail", Admin, DateTimeOffset.UtcNow);

        await new NotificationLayoutPublishedAuditEventHandler(_audit.Object, new CapturingLogger<NotificationLayoutPublishedAuditEventHandler>())
            .Handle(published, CancellationToken.None);

        _written!.Action.Should().Be(AuditActions.NotificationLayoutPublished).And.Be("notification-layout.published");
        _written.ActionType.Should().Be(AuditActionTypes.Administration);
        _written.PerformedBy.Should().Be(Admin);
        _written.EntityId.Should().Be(published.NotificationLayoutId);
        _written.ApplicationId.Should().Be(published.ApplicationId);
        _written.NewValues.Should().Be("""{"name":"Billing mail","channel":"Email"}""");
    }

    [Fact]
    public async Task ADeletedTemplate_LeavesARow_NamingWhoAndWhatIsLeftOfIt()
    {
        var deleted = new NotificationTemplateDeletedEvent(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), NotificationChannelType.Email, "sign-in", Admin, DateTimeOffset.UtcNow);

        await new NotificationTemplateDeletedAuditEventHandler(_audit.Object, new CapturingLogger<NotificationTemplateDeletedAuditEventHandler>())
            .Handle(deleted, CancellationToken.None);

        _written!.Action.Should().Be(AuditActions.NotificationTemplateDeleted).And.Be("notification-template.deleted");
        _written.ActionType.Should().Be(AuditActionTypes.Administration);
        _written.PerformedBy.Should().Be(Admin);
        _written.EntityId.Should().Be(deleted.NotificationTemplateId);
        _written.ApplicationId.Should().Be(deleted.ApplicationId);
        _written.OldValues.Should().Be("""{"typeCode":"sign-in","channel":"Email"}""");
    }

    [Fact]
    public async Task ATestMessage_LeavesARow_NamingWhoToWhomAndTheSubject()
    {
        var sent = new NotificationTestSentEvent(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 4, "ar", "someone@example.org", "Hello Jane", Admin, DateTimeOffset.UtcNow);

        await new NotificationTestSentAuditEventHandler(_audit.Object, new CapturingLogger<NotificationTestSentAuditEventHandler>())
            .Handle(sent, CancellationToken.None);

        _written!.Action.Should().Be(AuditActions.NotificationTemplateTestSent).And.Be("notification-template.test-sent");
        _written.ActionType.Should().Be(AuditActionTypes.Administration);
        _written.PerformedBy.Should().Be(Admin);
        _written.EntityId.Should().Be(sent.NotificationTemplateId);
        _written.ApplicationId.Should().Be(sent.ApplicationId);
        _written.NewValues.Should().Be("""{"versionNumber":4,"languageCode":"ar","recipientEmail":"someone@example.org","subject":"Hello Jane"}""");
    }

    [Fact]
    public async Task ARowThatCannotBeWritten_IsLogged_AndFailsNothing()
    {
        _audit.Setup(r => r.CreateAsync(It.IsAny<AuditLog>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("database down"));
        var layoutLog = new CapturingLogger<NotificationLayoutPublishedAuditEventHandler>();
        var templateLog = new CapturingLogger<NotificationTemplateDeletedAuditEventHandler>();
        var testLog = new CapturingLogger<NotificationTestSentAuditEventHandler>();

        await new NotificationLayoutPublishedAuditEventHandler(_audit.Object, layoutLog).Handle(
            new(Guid.NewGuid(), Guid.NewGuid(), null, NotificationChannelType.Email, "x", Admin, DateTimeOffset.UtcNow), CancellationToken.None);
        await new NotificationTemplateDeletedAuditEventHandler(_audit.Object, templateLog).Handle(
            new(Guid.NewGuid(), Guid.NewGuid(), null, NotificationChannelType.Email, "x", Admin, DateTimeOffset.UtcNow), CancellationToken.None);
        await new NotificationTestSentAuditEventHandler(_audit.Object, testLog).Handle(
            new(Guid.NewGuid(), Guid.NewGuid(), null, 1, "en", "someone@example.org", "x", Admin, DateTimeOffset.UtcNow), CancellationToken.None);

        layoutLog.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Error);
        templateLog.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Error);
        var line = testLog.Entries.Should().ContainSingle().Which;
        line.Level.Should().Be(LogLevel.Error);
        line.Message.Should().NotContain("someone@example.org");
    }

    /// <summary>Any address may be written to. The caller leaves while the message is on its way: it still arrives, and still leaves its row.</summary>
    [Fact]
    public async Task SendTest_ToAnotherAddress_AfterTheCallerLeft_IsSentAndAnnounced()
    {
        using var caller = new CancellationTokenSource();
        _channel.Setup(c => c.SendAsync(It.IsAny<RenderedNotification>(), It.IsAny<CancellationToken>()))
            .Returns(async (RenderedNotification _, CancellationToken token) =>
            {
                await caller.CancelAsync();
                token.ThrowIfCancellationRequested();
                return Result.Success;
            });

        var (template, result) = await SendTestAsync(enabled: true, caller.Token);

        result.IsError.Should().BeFalse();
        _channel.Verify(c => c.SendAsync(It.Is<RenderedNotification>(n => n.RecipientAddress == "someone@example.org"), It.IsAny<CancellationToken>()), Times.Once);
        _publisher.Verify(p => p.Publish(
            It.Is<NotificationTestSentEvent>(e =>
                e.NotificationTemplateId == template.Id && e.VersionNumber == 1 && e.LanguageCode == "en" && e.RecipientEmail == "someone@example.org" &&
                e.Subject == "Hello Jane" && e.TriggeredBy == Admin && e.EventId != Guid.Empty),
            CancellationToken.None), Times.Once);
        _publisher.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task SendTest_ThatDidNotGoOut_IsNotAnnounced(bool enabled, bool channelAnswersSuccess)
    {
        _channel.Setup(c => c.SendAsync(It.IsAny<RenderedNotification>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(channelAnswersSuccess ? Result.Success : NotificationErrors.SendFailed);

        var (_, result) = await SendTestAsync(enabled, CancellationToken.None);

        result.IsError.Should().Be(!channelAnswersSuccess);
        _channel.Verify(c => c.SendAsync(It.IsAny<RenderedNotification>(), It.IsAny<CancellationToken>()), Times.Once);
        _publisher.Invocations.Should().BeEmpty();
    }

    // ── Whose address it is (OI-341, T13) ───────────────────────────────────

    private static readonly Guid Session = Guid.NewGuid();

    /// <summary>To their own address, as the account has it now and has confirmed it, the message goes at once.</summary>
    [Theory]
    [InlineData("jane@example.org")]
    [InlineData("Jane@Example.ORG")]
    public async Task SendTest_ToOnesOwnConfirmedAddress_AsksForNoProof(string to)
    {
        var proof = GrantProofs.Guard(proved: false);
        GivenTheMessageLeaves();

        var (_, result) = await SendTestAsync(
            enabled: true, CancellationToken.None, to, TestHelpers.CreateUser(id: Admin, email: "jane@example.org"), proof);

        result.IsError.Should().BeFalse();
        proof.VerifyNoOtherCalls();
        VerifySentAndAnnounced(Times.Once());
    }

    /// <summary>
    /// To any other it waits for the proof. An address with a "+" in it is another address, and so is
    /// one the account has not confirmed, or has left: the token keeps the address it was issued with,
    /// and is never asked.
    /// </summary>
    /// <remarks>Deliberate breaks, verified red: the question dropped; an unconfirmed address counted as one's own.</remarks>
    [Theory]
    [InlineData("someone@example.org", "jane@example.org", true)]
    [InlineData("jane+x@example.org", "jane@example.org", true)]
    [InlineData("jane@example.org", "jane@example.org", false)]
    [InlineData("jane@example.org", "jane.new@example.org", true)]
    [InlineData("jane@example.org", null, false)]
    public async Task SendTest_ToAnyOtherAddress_GoesOut_OnlyAfterARecentProof(string to, string? account, bool confirmed)
    {
        var sender = account is null ? null : TestHelpers.CreateUser(id: Admin, email: account, emailConfirmed: confirmed);
        var notProved = GrantProofs.Guard(proved: false);
        GivenTheMessageLeaves();

        var (_, refused) = await SendTestAsync(enabled: true, CancellationToken.None, to, sender, notProved);

        refused.FirstError.Should().Be(AuthErrors.ReauthenticationRequired);
        notProved.Verify(g => g.EnsureRecentSignInAsync(Admin, Session, It.IsAny<CancellationToken>()), Times.Once);
        VerifySentAndAnnounced(Times.Never());

        var (_, sent) = await SendTestAsync(enabled: true, CancellationToken.None, to, sender, GrantProofs.Guard(proved: true));

        sent.IsError.Should().BeFalse();
        VerifySentAndAnnounced(Times.Once());
    }

    private void GivenTheMessageLeaves() =>
        _channel.Setup(c => c.SendAsync(It.IsAny<RenderedNotification>(), It.IsAny<CancellationToken>())).ReturnsAsync(Result.Success);

    private void VerifySentAndAnnounced(Times times)
    {
        _channel.Verify(c => c.SendAsync(It.IsAny<RenderedNotification>(), It.IsAny<CancellationToken>()), times);
        _publisher.Verify(p => p.Publish(It.IsAny<NotificationTestSentEvent>(), It.IsAny<CancellationToken>()), times);
    }

    private async Task<(NotificationTemplate Template, ErrorOr<Success> Result)> SendTestAsync(
        bool enabled,
        CancellationToken cancellationToken,
        string to = "someone@example.org",
        User? sender = null,
        Mock<IReauthenticationGuard>? proof = null)
    {
        var users = new Mock<IUserRepository>();
        users.Setup(r => r.GetByIdAsync(Admin, It.IsAny<CancellationToken>())).ReturnsAsync(sender);
        var typeId = Guid.NewGuid();
        var template = NotificationTemplate.Create(typeId, null, NotificationChannelType.Email, "en", Admin).Value;
        template.UpsertTranslation("en", "Hello {{ UserName }}", "<p>x</p>", null, Admin);
        var templates = new Mock<INotificationTemplateRepository>();
        templates.Setup(r => r.GetByIdAsync(template.Id, It.IsAny<CancellationToken>())).ReturnsAsync(template);
        var types = new Mock<INotificationTypeRepository>();
        types.Setup(r => r.GetByIdAsync(typeId, It.IsAny<CancellationToken>())).ReturnsAsync(new NotificationType(
            typeId, "sign-in", "Sign-in", null, true, "[]", """{"UserName":"Jane"}""", true, DateTime.UtcNow, Admin, null, null));
        var channels = new Mock<INotificationChannelFactory>();
        channels.Setup(f => f.GetChannel(NotificationChannelType.Email)).Returns(_channel.Object);

        var result = await new SendTestNotificationCommandHandler(
                templates.Object, types.Object, new Finishing.MessageKit().Service, channels.Object,
                TestHelpers.CreateOptions(new EmailSettings { Enabled = enabled }), users.Object, (proof ?? GrantProofs.Guard(proved: true)).Object,
                _publisher.Object, TimeProvider.System,
                new Mock<ILogger<SendTestNotificationCommandHandler>>().Object)
            .Handle(new SendTestNotificationCommand(template.Id, "en", to) { RequestedBy = Admin, ActorSessionId = Session }, cancellationToken);
        return (template, result);
    }
}
