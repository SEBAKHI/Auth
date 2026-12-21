using Auth.Application.Configuration;
using Auth.Application.Features.AccountDeletion.Common;
using Auth.Application.Features.AccountDeletion.ConfirmPublicDeletion;
using Auth.Application.Features.AccountDeletion.PublicRequestDeletion;
using Auth.Application.Features.Users.Common;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auth_API.Tests.AccountDeletion;

/// <summary>
/// Unit tests for the public no-login deletion flow: absolute anti-enumeration
/// on the request step, generic OTP errors and idempotent confirmation.
/// </summary>
public class PublicDeletionFlowTests
{
    private readonly Mock<IUserRepository> _userRepositoryMock = new();
    private readonly Mock<IAccountDeletionRequestRepository> _requestRepositoryMock = new();
    private readonly Mock<IOrganizationRepository> _organizationRepositoryMock = new();
    private readonly Mock<IAccountDeletionVerificationRepository> _verificationRepositoryMock = new();
    private readonly Mock<INotificationService> _notificationServiceMock = new();
    private readonly Mock<IOtpHasher> _otpHasherMock = new();
    private readonly Mock<IOtpGenerator> _otpGeneratorMock = new();
    // Left without a Setup on purpose: Moq defaults the bool to false, which is
    // the production shape, so every existing test runs with the OTP log shut.
    private readonly Mock<IEnvironmentInfo> _environmentInfoMock = new();
    // Hoisted out of the constructor: the logger mock used to be built inline and
    // dropped, so nothing could assert on what this service logs.
    private readonly Mock<ILogger<DeletionOtpService>> _otpLoggerMock = new();
    private readonly DeletionOtpService _otpService;
    private readonly AccountDeletionRequestor _requestor;
    private readonly SignInAllowanceSpy _signInAllowance = new();

    public PublicDeletionFlowTests()
    {
        _organizationRepositoryMock
            .Setup(r => r.GetByOwnerAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Organization>());
        _requestRepositoryMock
            .Setup(r => r.TryCreateAsync(It.IsAny<AccountDeletionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _otpGeneratorMock.Setup(g => g.GenerateNumericOtp(6)).Returns("123456");
        // No outstanding codes unless a test arranges some — the repository
        // contract is an empty list, never null.
        _verificationRepositoryMock
            .Setup(r => r.GetValidForEmailAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<AccountDeletionVerification>());
        _notificationServiceMock
            .Setup(s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success);

        var settings = TestHelpers.CreateOptions(new AccountDeletionSettings());
        _otpService = new DeletionOtpService(
            _verificationRepositoryMock.Object,
            _notificationServiceMock.Object,
            _otpGeneratorMock.Object,
            _otpHasherMock.Object,
            settings,
            // Email off, as in Development: the OTP-in-the-log gate is what these
            // tests pin. Explicit, because the class ships with email on (OI-78).
            TestHelpers.CreateOptions(new EmailSettings { Enabled = false }),
            _environmentInfoMock.Object,
            _otpLoggerMock.Object);
        _userRepositoryMock.SetupAuthorityChange();
        _requestor = new AccountDeletionRequestor(
            _requestRepositoryMock.Object,
            _userRepositoryMock.Object,
            AccountRules.Policy(users: _userRepositoryMock),
            new OwnedOrganizationDeletionGuard(
                _organizationRepositoryMock.Object,
                Mock.Of<IPublisher>(),
                new Mock<ILogger<OwnedOrganizationDeletionGuard>>().Object),
            new Mock<ICredentialRevocationService>().Object,
            new Mock<IPublisher>().Object,
            settings,
            new Mock<ILogger<AccountDeletionRequestor>>().Object);
    }

    private PublicRequestDeletionCommandHandler CreateRequestHandler() => new(
        _userRepositoryMock.Object, _otpService,
        new Mock<ILogger<PublicRequestDeletionCommandHandler>>().Object);

    private ConfirmPublicDeletionCommandHandler CreateConfirmHandler() => new(
        _userRepositoryMock.Object, _requestRepositoryMock.Object, _otpService, _requestor, _signInAllowance);

    [Fact]
    public async Task Request_UnknownEmail_AcknowledgesGenericallyWithoutSendingAnything()
    {
        var result = await CreateRequestHandler().Handle(
            new PublicRequestDeletionCommand("nobody@example.com"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _notificationServiceMock.Verify(
            s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Request_KnownEmail_SendsOtpWithSameGenericAcknowledgment()
    {
        var user = TestHelpers.CreateUser(email: "known@example.com");
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("known@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var result = await CreateRequestHandler().Handle(
            new PublicRequestDeletionCommand("known@example.com"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _verificationRepositoryMock.Verify(
            r => r.CreateAsync(It.IsAny<AccountDeletionVerification>(), It.IsAny<CancellationToken>()), Times.Once);
        _notificationServiceMock.Verify(
            s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Request_RateLimited_StillAcknowledgesGenerically()
    {
        var user = TestHelpers.CreateUser(email: "known@example.com");
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("known@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _verificationRepositoryMock
            .Setup(r => r.GetRecentCountAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(int.MaxValue);

        var result = await CreateRequestHandler().Handle(
            new PublicRequestDeletionCommand("known@example.com"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _notificationServiceMock.Verify(
            s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Request_EmailDisabledOutsideDevelopment_DoesNotLogTheOtp()
    {
        // The code IS the credential: it is the single factor behind an irreversible
        // deletion, and it is written in plaintext beside a masked address - the
        // low-value identifier hidden, the high-value secret printed. Issuance is
        // anonymous here, so anyone who knows an address can make the line fire.
        // Email:Enabled is a hot setting an operator can flip from the console in
        // production, so the environment is the only thing keeping the code out of a
        // production log. The mock defaults IsDevelopment to false.
        var user = TestHelpers.CreateUser(email: "known@example.com");
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("known@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var result = await CreateRequestHandler().Handle(
            new PublicRequestDeletionCommand("known@example.com"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        VerifyOtpLogged(Times.Never());
    }

    [Fact]
    public async Task Request_EmailDisabledInDevelopment_LogsTheOtp()
    {
        // The other half of the gate. With no mail server the log is the only place
        // the code exists, which is what makes the flow testable locally; a fix that
        // closed production by closing Development too would be a regression.
        _environmentInfoMock.Setup(e => e.IsDevelopment).Returns(true);
        var user = TestHelpers.CreateUser(email: "known@example.com");
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("known@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var result = await CreateRequestHandler().Handle(
            new PublicRequestDeletionCommand("known@example.com"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        VerifyOtpLogged(Times.Once());
    }

    /// <summary>
    /// Matches the message, not the level alone: this service writes two other
    /// Warnings - the issuance rate limit and the code-bound-to-another-account
    /// refusal - so the level on its own does not identify the OTP line.
    /// </summary>
    private void VerifyOtpLogged(Times times) =>
        _otpLoggerMock.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains("deletion OTP")),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            times);

    [Theory]
    [InlineData("unknownEmail")]
    [InlineData("wrongCode")]
    public async Task Confirm_EveryOtpFailureShape_ReturnsIdenticalInvalidOtp(string shape)
    {
        if (shape == "wrongCode")
        {
            var verification = AccountDeletionVerification.Create(Guid.NewGuid(), "a@b.com", "otp-hash");
            _verificationRepositoryMock
                .Setup(r => r.GetValidForEmailAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { verification });
            _otpHasherMock.Setup(h => h.Verify(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>())).Returns(false);
        }

        var result = await CreateConfirmHandler().Handle(
            new ConfirmPublicDeletionCommand("a@b.com", "000000"), CancellationToken.None);

        result.FirstError.Should().Be(AccountDeletionErrors.InvalidOtp);
    }

    [Fact]
    public async Task Confirm_ValidOtp_SchedulesDeletionViaTheSharedPipeline()
    {
        var user = TestHelpers.CreateUser(email: "a@b.com");
        var verification = AccountDeletionVerification.Create(user.Id, "a@b.com", "otp-hash");
        _verificationRepositoryMock
            .Setup(r => r.GetValidForEmailAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { verification });
        _otpHasherMock.Setup(h => h.Verify(It.IsAny<string>(), "123456", "otp-hash")).Returns(true);
        _userRepositoryMock
            .Setup(r => r.GetByIdIncludeDeletedAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var result = await CreateConfirmHandler().Handle(
            new ConfirmPublicDeletionCommand("a@b.com", "123456"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _requestRepositoryMock.Verify(
            r => r.TryCreateAsync(
                It.Is<AccountDeletionRequest>(req => req.Source == AccountDeletionSource.PublicWeb),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Confirm_AccountAlreadyPendingDeletion_IsIdempotentSuccess()
    {
        var user = TestHelpers.CreateUser(email: "a@b.com", isDeleted: true, deletedAt: DateTime.UtcNow);
        var verification = AccountDeletionVerification.Create(user.Id, "a@b.com", "otp-hash");
        _verificationRepositoryMock
            .Setup(r => r.GetValidForEmailAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { verification });
        _otpHasherMock.Setup(h => h.Verify(It.IsAny<string>(), "123456", "otp-hash")).Returns(true);
        _userRepositoryMock
            .Setup(r => r.GetByIdIncludeDeletedAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _requestRepositoryMock
            .Setup(r => r.GetActiveByUserIdAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccountDeletionRequest.Create(
                user.Id, AccountDeletionSource.InApp, TimeSpan.FromDays(30), "2026.07", user.Id));

        var result = await CreateConfirmHandler().Handle(
            new ConfirmPublicDeletionCommand("a@b.com", "123456"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _requestRepositoryMock.Verify(
            r => r.TryCreateAsync(It.IsAny<AccountDeletionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    #region OI-326 B1: the sign-in allowance

    [Fact]
    public async Task Confirm_ARightCode_MarksTheSuccess_NamingItsAccount()
    {
        var user = TestHelpers.CreateUser(email: "a@b.com");
        var verification = AccountDeletionVerification.Create(user.Id, "a@b.com", "otp-hash");
        _verificationRepositoryMock
            .Setup(r => r.GetValidForEmailAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { verification });
        _otpHasherMock.Setup(h => h.Verify(It.IsAny<string>(), "123456", "otp-hash")).Returns(true);
        _userRepositoryMock
            .Setup(r => r.GetByIdIncludeDeletedAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        await CreateConfirmHandler().Handle(new ConfirmPublicDeletionCommand("a@b.com", "123456"), CancellationToken.None);

        _signInAllowance.SecretsAccepted.Should().Be(1);
        _signInAllowance.Proofs.Should().Equal(SignInProof.Account(user.Id));
    }

    /// <summary>
    /// Deviation 470 (b): a code whose row names no account still names something, its own row, so
    /// its success takes from a window like every other.
    /// </summary>
    [Fact]
    public async Task Confirm_ARightCodeWhoseRowNamesNoAccount_NamesTheCodesRow()
    {
        var verification = new AccountDeletionVerification(
            Guid.NewGuid(), userId: null, "a@b.com", "otp-hash", DateTime.UtcNow.AddMinutes(15), usedAt: null, attemptCount: 0, DateTime.UtcNow);
        _verificationRepositoryMock
            .Setup(r => r.GetValidForEmailAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { verification });
        _otpHasherMock.Setup(h => h.Verify(It.IsAny<string>(), "123456", "otp-hash")).Returns(true);

        var result = await CreateConfirmHandler().Handle(new ConfirmPublicDeletionCommand("a@b.com", "123456"), CancellationToken.None);

        result.FirstError.Code.Should().Be(AccountDeletionErrors.InvalidOtp.Code);
        _signInAllowance.Proofs.Should().Equal(SignInProof.EmailCode(verification.Id));
    }

    [Fact]
    public async Task Confirm_AWrongCode_MarksNothing()
    {
        var verification = AccountDeletionVerification.Create(Guid.NewGuid(), "a@b.com", "otp-hash");
        _verificationRepositoryMock
            .Setup(r => r.GetValidForEmailAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { verification });
        _otpHasherMock.Setup(h => h.Verify(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>())).Returns(false);

        await CreateConfirmHandler().Handle(new ConfirmPublicDeletionCommand("a@b.com", "000000"), CancellationToken.None);

        _signInAllowance.SecretsAccepted.Should().Be(0);
    }

    #endregion
}
