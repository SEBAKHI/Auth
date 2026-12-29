using Auth.Application.Configuration;
using Auth.Application.Features.AccountDeletion.Common;
using Auth.Application.Features.AccountDeletion.SendDeletionReauthCode;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Tests.Helpers;
using ErrorOr;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.AccountDeletion;

/// <summary>
/// OI-346: the code a signed-in person asks for before deleting their account. Every request sends a new code in the
/// place of the live one, and a code nobody received does not stay live.
/// </summary>
public class SendDeletionReauthCodeCommandHandlerTests
{
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IAccountDeletionVerificationRepository> _codes = new();
    private readonly Mock<INotificationService> _notifications = new();
    private readonly User _user = TestHelpers.CreateUser(email: "person@example.com");
    private readonly List<string> _acts = [];
    private readonly SendDeletionReauthCodeCommandHandler _handler;

    public SendDeletionReauthCodeCommandHandlerTests()
    {
        _users.Setup(u => u.GetByIdAsync(_user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_user);
        _codes.Setup(c => c.InvalidateAllForUserAsync(_user.Id, It.IsAny<CancellationToken>()))
            .Callback(() => _acts.Add("the live code ends")).Returns(Task.CompletedTask);
        ArrangeStoreAnswers(stored: true);
        ArrangeMailAnswers(Result.Success);

        var generator = new Mock<IOtpGenerator>();
        generator.Setup(g => g.GenerateNumericOtp(6)).Returns("123456");
        _handler = new SendDeletionReauthCodeCommandHandler(
            _users.Object,
            new DeletionOtpService(
                _codes.Object,
                _notifications.Object,
                generator.Object,
                Mock.Of<IOtpHasher>(hasher => hasher.Hash(_user.Id.ToString(), "123456") == "otp-hash"),
                TestHelpers.CreateOptions(new AccountDeletionSettings()),
                TestHelpers.CreateOptions(new EmailSettings { MaxOtpRequestsPerWindow = 3 }),
                Mock.Of<IEnvironmentInfo>(),
                NullLogger<DeletionOtpService>.Instance));
    }

    private void ArrangeStoreAnswers(bool stored) =>
        _codes.Setup(c => c.TryCreateAsync(It.IsAny<AccountDeletionVerification>(), It.IsAny<CancellationToken>()))
            .Callback(() => _acts.Add("the new code is offered")).ReturnsAsync(stored);

    private void ArrangeMailAnswers(ErrorOr<Success> answer) =>
        _notifications.Setup(n => n.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .Callback(() => _acts.Add("the mail goes")).ReturnsAsync(answer);

    private Task<ErrorOr<Success>> Ask() =>
        _handler.Handle(new SendDeletionReauthCodeCommand(_user.Id), CancellationToken.None);

    [Fact]
    public async Task Handle_ANewCode_TakesThePlaceOfTheLiveOne()
    {
        var result = await Ask();

        result.IsError.Should().BeFalse();
        _acts.Should().Equal("the live code ends", "the new code is offered", "the mail goes");
        _codes.Verify(
            c => c.TryCreateAsync(
                It.Is<AccountDeletionVerification>(code => code.UserId == _user.Id && code.OtpHash == "otp-hash"),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_PastTheLimitOfAMinute_EndsNothing()
    {
        _codes.Setup(c => c.GetRecentCountAsync(_user.Id, It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync(3);

        var result = await Ask();

        result.FirstError.Should().Be(AccountDeletionErrors.TooManyRequests);
        _acts.Should().BeEmpty("the code in the inbox is the one the person still has");
    }

    [Fact]
    public async Task Handle_ACodeThePublicPageMadeInBetween_IsAnsweredLikeANewOne_AndNothingIsMailed()
    {
        // That code is on its way to the same inbox, and it works here.
        ArrangeStoreAnswers(stored: false);

        var result = await Ask();

        result.IsError.Should().BeFalse();
        _acts.Should().Equal("the live code ends", "the new code is offered");
    }

    [Fact]
    public async Task Handle_AMailThatIsNotHandedOver_EndsItsCode()
    {
        ArrangeMailAnswers(NotificationErrors.SendFailed);

        var result = await Ask();

        result.FirstError.Should().Be(EmailVerificationErrors.EmailSendFailed);
        _acts.Should().Equal("the live code ends", "the new code is offered", "the mail goes", "the live code ends");
    }
}
