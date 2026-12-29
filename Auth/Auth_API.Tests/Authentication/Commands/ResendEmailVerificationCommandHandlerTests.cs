using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.ResendEmailVerification;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Tests.Helpers;
using ErrorOr;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Authentication.Commands;

public class ResendEmailVerificationCommandHandlerTests
{
    private readonly Mock<IUserRepository> _userRepositoryMock;
    private readonly Mock<IEmailVerificationTokenRepository> _tokenRepositoryMock;
    private readonly Mock<INotificationService> _notificationServiceMock;
    private readonly Mock<IOtpGenerator> _otpGeneratorMock;
    private readonly Mock<IOtpHasher> _otpHasherMock;
    private readonly Mock<IEnvironmentInfo> _environmentInfoMock;
    private readonly Mock<ILogger<ResendEmailVerificationCommandHandler>> _loggerMock;
    private readonly EmailSettings _emailSettings;
    private readonly ResendEmailVerificationCommandHandler _handler;

    public ResendEmailVerificationCommandHandlerTests()
    {
        _userRepositoryMock = new Mock<IUserRepository>();
        _tokenRepositoryMock = new Mock<IEmailVerificationTokenRepository>();
        // No code is live unless a test says so, and the store takes the new one.
        _tokenRepositoryMock
            .Setup(r => r.TryCreateAsync(It.IsAny<EmailVerificationToken>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _notificationServiceMock = new Mock<INotificationService>();
        _otpGeneratorMock = new Mock<IOtpGenerator>();
        _otpHasherMock = new Mock<IOtpHasher>();
        // Left without a Setup on purpose: Moq defaults the bool to false, which is
        // the production shape, so every existing test runs with the OTP log shut.
        _environmentInfoMock = new Mock<IEnvironmentInfo>();
        _loggerMock = new Mock<ILogger<ResendEmailVerificationCommandHandler>>();

        _emailSettings = new EmailSettings
        {
            OtpExpirationMinutes = 15,
            MaxOtpRequestsPerWindow = 3,
            RateLimitWindowSeconds = 60,
            Enabled = true
        };

        _handler = new ResendEmailVerificationCommandHandler(
            _userRepositoryMock.Object,
            _tokenRepositoryMock.Object,
            _notificationServiceMock.Object,
            _otpGeneratorMock.Object,
            _otpHasherMock.Object,
            TestHelpers.CreateOptions(_emailSettings),
            _environmentInfoMock.Object,
            _loggerMock.Object);
    }

    [Fact]
    public async Task Handle_ValidRequest_SendsVerificationEmail()
    {
        // Arrange
        var user = TestHelpers.CreateUser(email: "test@example.com", emailConfirmed: false);
        var command = new ResendEmailVerificationCommand("test@example.com");

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(command.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _tokenRepositoryMock
            .Setup(r => r.GetRecentTokenCountAsync(user.Email, _emailSettings.RateLimitWindow, It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);
        _otpGeneratorMock
            .Setup(g => g.GenerateNumericOtp(6))
            .Returns("123456");
        _otpHasherMock
            .Setup(h => h.Hash(It.IsAny<string>(), "123456"))
            .Returns("hashed-otp");
        _notificationServiceMock
            .Setup(s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        result.Value.MaskedEmail.Should().NotBeNullOrEmpty();
        _tokenRepositoryMock.Verify(
            r => r.InvalidateAllForUserAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never(), "a code that was mailed stays live");
        _tokenRepositoryMock.Verify(
            r => r.TryCreateAsync(It.IsAny<EmailVerificationToken>(), It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task Handle_NonExistentEmail_ReturnsFakeResponseToPreventEnumeration()
    {
        // Arrange
        var command = new ResendEmailVerificationCommand("nonexistent@example.com");

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(command.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        _notificationServiceMock.Verify(
            s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Fact]
    public async Task ResendForAConfirmedAccount_AnswersExactlyAsAnUnknownAddress()
    {
        // This endpoint is anonymous and reachable twenty times a minute per
        // client. Until this test, a confirmed account answered "already
        // verified" and an unknown address answered success — a registered-or-
        // not oracle that the verify-first registration flow closes everywhere
        // else. Both must now answer the same generic shape, and neither may
        // send anything.
        var confirmed = TestHelpers.CreateUser(email: "verified@example.com", emailConfirmed: true);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("verified@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(confirmed);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("unknown@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        var forConfirmed = await _handler.Handle(new ResendEmailVerificationCommand("verified@example.com"), CancellationToken.None);
        var forUnknown = await _handler.Handle(new ResendEmailVerificationCommand("unknown@example.com"), CancellationToken.None);

        forConfirmed.IsError.Should().BeFalse("a confirmed account must not be distinguishable from an unknown address");
        forUnknown.IsError.Should().BeFalse();
        forConfirmed.Value.MaskedEmail.Should().Be("v****d@example.com");
        forUnknown.Value.MaskedEmail.Should().Be("u****n@example.com");
        forConfirmed.Value.ExpiresAt.Should().BeCloseTo(forUnknown.Value.ExpiresAt, TimeSpan.FromSeconds(5),
            "both branches quote the same nominal expiry");

        _notificationServiceMock.Verify(
            s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _tokenRepositoryMock.Verify(
            r => r.TryCreateAsync(It.IsAny<EmailVerificationToken>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task MaskedEmail_IsComputedFromTheNormalizedInput_InEveryBranch()
    {
        // The stored address is lower-case; the typed one need not be. Masking
        // the stored one for a known account and the typed one for an unknown
        // address let the letter case of the reply say which branch ran.
        var user = TestHelpers.CreateUser(email: "jane.doe@example.com", emailConfirmed: false);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(" Jane.Doe@Example.COM ", It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(" Nobody.Here@Example.COM ", It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);
        _tokenRepositoryMock
            .Setup(r => r.GetValidTokenForUserAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(EmailVerificationToken.Create(user.Id, "hash", user.Email, 15));

        var known = await _handler.Handle(new ResendEmailVerificationCommand(" Jane.Doe@Example.COM "), CancellationToken.None);
        var unknown = await _handler.Handle(new ResendEmailVerificationCommand(" Nobody.Here@Example.COM "), CancellationToken.None);

        known.Value.MaskedEmail.Should().Be("j****e@example.com", "the mask is derived from the trimmed, lower-cased input");
        unknown.Value.MaskedEmail.Should().Be("n****e@example.com", "the same derivation, for a branch that found nothing");
    }

    [Fact]
    public async Task Handle_RateLimitExceeded_ReturnsError()
    {
        // Arrange
        var user = TestHelpers.CreateUser(email: "test@example.com", emailConfirmed: false);
        var command = new ResendEmailVerificationCommand("test@example.com");

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(command.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _tokenRepositoryMock
            .Setup(r => r.GetRecentTokenCountAsync(user.Email, _emailSettings.RateLimitWindow, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_emailSettings.MaxOtpRequestsPerWindow);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(EmailVerificationErrors.TooManyRequests.Code);
    }

    [Fact]
    public async Task Handle_EmailSendFails_ReturnsError()
    {
        // Arrange
        var user = TestHelpers.CreateUser(email: "test@example.com", emailConfirmed: false);
        var command = new ResendEmailVerificationCommand("test@example.com");

        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(command.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _tokenRepositoryMock
            .Setup(r => r.GetRecentTokenCountAsync(user.Email, _emailSettings.RateLimitWindow, It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);
        _otpGeneratorMock
            .Setup(g => g.GenerateNumericOtp(6))
            .Returns("123456");
        _otpHasherMock
            .Setup(h => h.Hash(It.IsAny<string>(), "123456"))
            .Returns("hashed-otp");
        _notificationServiceMock
            .Setup(s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<Success>)NotificationErrors.SendFailed);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(EmailVerificationErrors.EmailSendFailed.Code);
        _tokenRepositoryMock.Verify(
            r => r.InvalidateAllForUserAsync(user.Id, It.IsAny<CancellationToken>()),
            Times.Once(), "nobody received the code, so the next request has to make another");
    }

    [Fact]
    public async Task Handle_ACodeStoredByARequestThatArrivedTogether_AnswersLikeAFreshIssue()
    {
        // OI-346: the look finds no live code and the store does, so another request made one in between. That code is
        // on its way to the same inbox: nothing is mailed, and nothing is printed, for a code that was not stored.
        _environmentInfoMock.Setup(e => e.IsDevelopment).Returns(true);
        ArrangeOtpLogPath();
        _tokenRepositoryMock
            .Setup(r => r.TryCreateAsync(It.IsAny<EmailVerificationToken>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var result = await _handler.Handle(new ResendEmailVerificationCommand("test@example.com"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.MaskedEmail.Should().Be("t**t@example.com");
        result.Value.ExpiresAt.Should().BeCloseTo(DateTime.UtcNow.AddMinutes(15), TimeSpan.FromMinutes(1));
        _notificationServiceMock.Verify(
            s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _tokenRepositoryMock.Verify(
            r => r.InvalidateAllForUserAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyOtpLogged(Times.Never());
    }

    private const string LoggedOtp = "123456";

    /// <summary>
    /// Arranges the single path that reaches the OTP log line: an existing,
    /// unverified user, under the rate limit, with mail turned off. Deliberately
    /// avoids the two early-return branches so the only Warning the handler can
    /// write on this path is the one under test.
    /// </summary>
    private void ArrangeOtpLogPath()
    {
        // This class enables email in its setup, unlike the forgot-password one.
        _emailSettings.Enabled = false;

        var user = TestHelpers.CreateUser(email: "test@example.com", emailConfirmed: false);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("test@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _tokenRepositoryMock
            .Setup(r => r.GetRecentTokenCountAsync(user.Email, _emailSettings.RateLimitWindow, It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);
        _otpGeneratorMock
            .Setup(g => g.GenerateNumericOtp(6))
            .Returns(LoggedOtp);
        _otpHasherMock
            .Setup(h => h.Hash(It.IsAny<string>(), LoggedOtp))
            .Returns("hashed-otp");
        _notificationServiceMock
            .Setup(s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success);
    }

    [Fact]
    public async Task Handle_EmailDisabledOutsideDevelopment_DoesNotLogTheOtp()
    {
        // The code IS the credential: presenting it confirms ownership of the
        // address, and it is written unmasked - the address beside it is masked,
        // the code is not. Email:Enabled is a hot setting an operator can flip from
        // the console in production, so the environment is the only thing keeping a
        // live code out of a production log. The mock defaults IsDevelopment to
        // false.
        ArrangeOtpLogPath();

        var result = await _handler.Handle(
            new ResendEmailVerificationCommand("test@example.com"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        VerifyOtpLogged(Times.Never());
    }

    [Fact]
    public async Task Handle_EmailDisabledInDevelopment_LogsTheOtp()
    {
        // The other half of the gate. With no mail server the log is the only place
        // the code exists, which is what makes the flow testable locally; a fix that
        // closed production by closing Development too would be a regression.
        _environmentInfoMock.Setup(e => e.IsDevelopment).Returns(true);
        ArrangeOtpLogPath();

        var result = await _handler.Handle(
            new ResendEmailVerificationCommand("test@example.com"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        VerifyOtpLogged(Times.Once());
    }

    /// <summary>
    /// Matches the message, not the level alone: this handler writes two other
    /// Warnings - the unknown-email and rate-limit lines - so a level-only
    /// assertion would be pinned to the arrangement rather than to the line under
    /// test. The substring carries the OTP itself, which is the thing that must not
    /// reach the log.
    /// </summary>
    private void VerifyOtpLogged(Times times) =>
        _loggerMock.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains($": {LoggedOtp} (expires in")),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            times);

    [Fact]
    public async Task Handle_LiveCodeExists_ReissuesNothingAndAnswersLikeAFreshIssue()
    {
        // Arrange — the owner's code is still in their inbox
        var user = TestHelpers.CreateUser(email: "test@example.com", emailConfirmed: false);
        var command = new ResendEmailVerificationCommand("test@example.com");
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(command.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _tokenRepositoryMock
            .Setup(r => r.GetValidTokenForUserAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateEmailVerificationToken(userId: user.Id, email: user.Email));

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert — a repeat request, the owner's or a stranger's, must not touch that code
        result.IsError.Should().BeFalse();
        result.Value.MaskedEmail.Should().NotBeNullOrEmpty();
        _tokenRepositoryMock.Verify(
            r => r.InvalidateAllForUserAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never());
        _tokenRepositoryMock.Verify(
            r => r.TryCreateAsync(It.IsAny<EmailVerificationToken>(), It.IsAny<CancellationToken>()),
            Times.Never());
        _notificationServiceMock.Verify(
            s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Fact]
    public async Task Handle_LiveCodeAttemptsExhausted_IssuesAFreshOne()
    {
        // Arrange — a burned code is not live: its owner must be able to get another
        var user = TestHelpers.CreateUser(email: "test@example.com", emailConfirmed: false);
        var command = new ResendEmailVerificationCommand("test@example.com");
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync(command.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _tokenRepositoryMock
            .Setup(r => r.GetValidTokenForUserAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateEmailVerificationToken(
                userId: user.Id, email: user.Email, attemptCount: EmailVerificationToken.MaxAttempts));
        _tokenRepositoryMock
            .Setup(r => r.GetRecentTokenCountAsync(user.Email, _emailSettings.RateLimitWindow, It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);
        _otpGeneratorMock.Setup(g => g.GenerateNumericOtp(6)).Returns("123456");
        _otpHasherMock.Setup(h => h.Hash(It.IsAny<string>(), "123456")).Returns("hashed-otp");
        _notificationServiceMock
            .Setup(s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.Should().BeFalse();
        _tokenRepositoryMock.Verify(
            r => r.TryCreateAsync(It.IsAny<EmailVerificationToken>(), It.IsAny<CancellationToken>()),
            Times.Once());
    }
}
