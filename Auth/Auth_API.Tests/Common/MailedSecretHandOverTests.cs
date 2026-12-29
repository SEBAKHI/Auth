using Auth.Application.Common;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Errors;
using Auth_API.Tests.Helpers;
using ErrorOr;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Auth_API.Tests.Common;

/// <summary>OI-346: a code or a link whose mail nobody took does not stay live.</summary>
public class MailedSecretHandOverTests
{
    private static readonly Guid Account = Guid.NewGuid();

    private readonly Mock<INotificationService> _notifications = new();
    private readonly CapturingLogger<MailedSecretHandOverTests> _logger = new();
    private readonly List<CancellationToken> _endings = [];

    private Task<ErrorOr<Success>> HandOver(CancellationToken cancellationToken = default, Exception? endingFails = null) =>
        _notifications.Object.SendOrEndAsync(
            new NotificationRequest { TypeCode = "code", RecipientAddress = "a@example.com", RecipientUserId = Account },
            _logger,
            token =>
            {
                _endings.Add(token);
                return endingFails is null ? Task.CompletedTask : Task.FromException(endingFails);
            },
            cancellationToken);

    private Moq.Language.Flow.ISetup<INotificationService, Task<ErrorOr<Success>>> Send() =>
        _notifications.Setup(n => n.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()));

    [Fact]
    public async Task AMailThatWasTaken_EndsNothing()
    {
        Send().ReturnsAsync(Result.Success);

        (await HandOver()).IsError.Should().BeFalse();

        _endings.Should().BeEmpty();
    }

    [Fact]
    public async Task AMailThatWasRefused_EndsTheCodeOnce_AndSaysSo()
    {
        Send().ReturnsAsync((ErrorOr<Success>)NotificationErrors.SendFailed);

        (await HandOver()).FirstError.Should().Be(NotificationErrors.SendFailed);

        _endings.Should().ContainSingle();
    }

    [Fact]
    public async Task AHandOverThatBreaksOff_EndsTheCodeOnce_AndTheFaultGoesOn()
    {
        Send().ThrowsAsync(new TimeoutException("the queue of mails did not answer"));

        await this.Invoking(_ => HandOver()).Should().ThrowAsync<TimeoutException>();

        _endings.Should().ContainSingle();
    }

    [Fact]
    public async Task ACallerWhoLeaves_EndsTheHandOver_AndNotTheEnding()
    {
        using var left = new CancellationTokenSource();
        await left.CancelAsync();
        Send().ThrowsAsync(new OperationCanceledException(left.Token));

        await this.Invoking(_ => HandOver(left.Token)).Should().ThrowAsync<OperationCanceledException>();

        _endings.Should().ContainSingle().Which.CanBeCanceled.Should().BeFalse("the code still has to end");
    }

    [Fact]
    public async Task AnEndingThatFailsAsWell_IsALineWithTheAccount_AndHidesNeitherTheAnswerNorTheFault()
    {
        var endingFails = new InvalidOperationException("the database did not answer");

        Send().ReturnsAsync((ErrorOr<Success>)NotificationErrors.SendFailed);
        (await HandOver(endingFails: endingFails)).FirstError.Should().Be(NotificationErrors.SendFailed);

        Send().ThrowsAsync(new TimeoutException("the queue of mails did not answer"));
        await this.Invoking(_ => HandOver(endingFails: endingFails)).Should().ThrowAsync<TimeoutException>();

        _logger.Entries.Should().HaveCount(2).And.OnlyContain(line =>
            line.Level == LogLevel.Error && line.Exception == endingFails && line.Message.Contains(Account.ToString()));
    }
}
