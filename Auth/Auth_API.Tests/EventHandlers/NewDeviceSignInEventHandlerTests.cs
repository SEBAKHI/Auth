using Auth_API.Modules.Authentication.EventHandlers;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth_API.Tests.Helpers;
using ErrorOr;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.EventHandlers;

/// <summary>
/// S25 PR A (AD15): the new-device notice runs after the sign-in is recorded, so
/// nothing it does may reach the publisher. A fault is one Error line; only the
/// cancellation of its own token passes.
/// </summary>
/// <remarks>Deliberate break: remove the catch. The two fault cases turn red.</remarks>
public class NewDeviceSignInEventHandlerTests
{
    private readonly Mock<INotificationService> _notifications = new();
    private readonly CapturingLogger<NewDeviceSignInEventHandler> _log = new();

    private static readonly NewDeviceSignInEvent Notice = new(
        Guid.NewGuid(), "owner@example.com", "Jane Doe", "Chrome on Windows", "203.0.113.10",
        new DateTime(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc));

    private NewDeviceSignInEventHandler Handler() => new(
        _notifications.Object,
        TestHelpers.CreateOptions(new EmailSettings { FrontendBaseUrl = "https://accounts.example.com/" }),
        _log);

    [Fact]
    public async Task SendsTheNewDeviceNotice()
    {
        NotificationRequest? sent = null;
        _notifications
            .Setup(s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .Callback<NotificationRequest, CancellationToken>((request, _) => sent = request)
            .ReturnsAsync(Result.Success);

        await Handler().Handle(Notice, CancellationToken.None);

        sent.Should().NotBeNull();
        sent!.TypeCode.Should().Be(NotificationTypeCodes.NewDeviceSignIn);
        sent.RecipientUserId.Should().Be(Notice.UserId);
        _log.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task AThrowingSender_DoesNotEscape_AndIsOneErrorLine()
    {
        _notifications
            .Setup(s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("template store unavailable"));

        var act = () => Handler().Handle(Notice, CancellationToken.None);

        await act.Should().NotThrowAsync();
        var line = _log.Entries.Should().ContainSingle().Subject;
        line.Level.Should().Be(LogLevel.Error);
        line.Exception.Should().BeOfType<InvalidOperationException>();
        line.Values.Should().Contain(Notice.UserId.ToString());
    }

    [Fact]
    public async Task ACancellationNotOfItsOwnToken_IsCaughtLikeAnyFault()
    {
        // A timeout inside the sender surfaces as a cancellation the handler did not ask for.
        _notifications
            .Setup(s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("smtp timed out"));

        var act = () => Handler().Handle(Notice, CancellationToken.None);

        await act.Should().NotThrowAsync();
        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task ItsOwnCancellation_Passes()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        _notifications
            .Setup(s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException(cancelled.Token));

        var act = () => Handler().Handle(Notice, cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _log.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task AFailedSendResult_IsStillOneErrorLine()
    {
        _notifications
            .Setup(s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<Success>)Error.Failure("Notification.Failed", "no template"));

        await Handler().Handle(Notice, CancellationToken.None);

        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error);
    }
}
