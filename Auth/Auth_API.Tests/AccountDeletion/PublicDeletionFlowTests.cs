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
/// on the request step, one live code at a time, generic OTP errors, the number of
/// wrong codes an account may take there in a day, and idempotent confirmation.
/// </summary>
public class PublicDeletionFlowTests
{
    // The setting's number, and not the one it ships with.
    private const int WrongCodesPerDay = 12;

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
        // No code is live unless a test arranges one, and the store takes a new one.
        _verificationRepositoryMock
            .Setup(r => r.TryCreateAsync(It.IsAny<AccountDeletionVerification>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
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
            TestHelpers.CreateOptions(new EmailSettings { Enabled = false, MaxWrongCodesPerDay = WrongCodesPerDay }),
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

    /// <summary>The account is found by its address, waiting for its deletion or not, and holds one live code.</summary>
    private AccountDeletionVerification ArrangeLiveCode(User user, bool matches = true)
    {
        var live = AccountDeletionVerification.Create(user.Id, user.Email, "otp-hash");
        _userRepositoryMock
            .Setup(r => r.GetByEmailIncludeDeletedAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _verificationRepositoryMock
            .Setup(r => r.GetLiveAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(live);
        _verificationRepositoryMock
            .Setup(r => r.TryReserveAttemptAsync(live, WrongCodesPerDay, It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);
        _otpHasherMock.Setup(h => h.Verify(user.Id.ToString(), "123456", "otp-hash")).Returns(matches);
        _verificationRepositoryMock
            .Setup(r => r.TryConsumeAsync(live.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        return live;
    }

    private void VerifyNothingIsDeleted() =>
        _requestRepositoryMock.Verify(
            r => r.TryCreateAsync(It.IsAny<AccountDeletionRequest>(), It.IsAny<CancellationToken>()), Times.Never);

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
            r => r.TryCreateAsync(
                It.Is<AccountDeletionVerification>(code => code.UserId == user.Id), It.IsAny<CancellationToken>()),
            Times.Once);
        _verificationRepositoryMock.Verify(
            r => r.InvalidateAllForUserAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never,
            "anybody can ask here, so asking ends no code");
        _notificationServiceMock.Verify(
            s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Request_WhileACodeIsLive_SendsNothing_AndTheCodeInTheInboxStillWorks()
    {
        // OI-346: anybody who knows an address can ask here. The code its owner holds stays the one that works, the
        // answer is the one a new code gets, and nothing is printed for a code that was not stored.
        _environmentInfoMock.Setup(e => e.IsDevelopment).Returns(true);
        var user = TestHelpers.CreateUser(email: "known@example.com");
        var held = ArrangeLiveCode(user);
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("known@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _verificationRepositoryMock
            .Setup(r => r.TryCreateAsync(It.IsAny<AccountDeletionVerification>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var asked = await CreateRequestHandler().Handle(
            new PublicRequestDeletionCommand("known@example.com"), CancellationToken.None);

        asked.IsError.Should().BeFalse();
        _notificationServiceMock.Verify(
            s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _verificationRepositoryMock.Verify(
            r => r.InvalidateAllForUserAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyOtpLogged(Times.Never());

        var confirmed = await CreateConfirmHandler().Handle(
            new ConfirmPublicDeletionCommand("known@example.com", "123456"), CancellationToken.None);

        confirmed.IsError.Should().BeFalse();
        _verificationRepositoryMock.Verify(r => r.TryConsumeAsync(held.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Request_AMailThatIsNotHandedOver_EndsTheCode_AndAnswersTheSame()
    {
        // OI-346: a live code nobody received would hold every new one back until it expired.
        var user = TestHelpers.CreateUser(email: "known@example.com");
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("known@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _notificationServiceMock
            .Setup(s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<Success>)NotificationErrors.SendFailed);

        var result = await CreateRequestHandler().Handle(
            new PublicRequestDeletionCommand("known@example.com"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _verificationRepositoryMock.Verify(
            r => r.InvalidateAllForUserAsync(user.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Request_RateLimited_StillAcknowledgesGenerically()
    {
        var user = TestHelpers.CreateUser(email: "known@example.com");
        _userRepositoryMock
            .Setup(r => r.GetByEmailAsync("known@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _verificationRepositoryMock
            .Setup(r => r.GetRecentCountAsync(user.Id, It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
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
    /// Warnings - the issuance rate limit and the refused attempt - so the level
    /// on its own does not identify the OTP line.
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
    [InlineData("unknownEmail", null)]
    [InlineData("noLiveCode", "no live code")]
    [InlineData("wrongCode", "wrong code")]
    [InlineData("codeOutOfAttempts", "EmailVerification.InvalidOrExpiredOtp")]
    [InlineData("codeUsedByAnotherRequest", "code used or replaced")]
    [InlineData("fullDay", "EmailVerification.WrongCodeLimitReached")]
    public async Task Confirm_EveryOtpFailureShape_ReturnsIdenticalInvalidOtp_AndDeletesNothing_AndTheLogNamesTheReason(
        string shape, string? reason)
    {
        var user = TestHelpers.CreateUser(email: "a@b.com");
        var live = ArrangeLiveCode(user, matches: shape != "wrongCode");
        switch (shape)
        {
            case "unknownEmail":
                _userRepositoryMock
                    .Setup(r => r.GetByEmailIncludeDeletedAsync("a@b.com", It.IsAny<CancellationToken>()))
                    .ReturnsAsync((User?)null);
                break;
            case "noLiveCode":
                _verificationRepositoryMock
                    .Setup(r => r.GetLiveAsync(user.Id, It.IsAny<CancellationToken>()))
                    .ReturnsAsync((AccountDeletionVerification?)null);
                break;
            case "codeOutOfAttempts":
                ArrangeRefusedAttempt(live, EmailVerificationErrors.InvalidOrExpiredOtp);
                break;
            case "codeUsedByAnotherRequest":
                _verificationRepositoryMock
                    .Setup(r => r.TryConsumeAsync(live.Id, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(false);
                break;
            case "fullDay":
                ArrangeRefusedAttempt(live, EmailVerificationErrors.WrongCodeLimitReached);
                break;
        }

        var result = await CreateConfirmHandler().Handle(
            new ConfirmPublicDeletionCommand("a@b.com", "123456"), CancellationToken.None);

        result.Errors.Should().Equal(AccountDeletionErrors.InvalidOtp);
        VerifyNothingIsDeleted();
        if (reason is not null)
        {
            VerifyTheLogNames(user, reason);
        }
    }

    private void ArrangeRefusedAttempt(AccountDeletionVerification live, Error reason) =>
        _verificationRepositoryMock
            .Setup(r => r.TryReserveAttemptAsync(live, WrongCodesPerDay, It.IsAny<CancellationToken>()))
            .ReturnsAsync(reason);

    [Theory]
    [InlineData("EmailVerification.WrongCodeLimitReached")]
    [InlineData("EmailVerification.InvalidOrExpiredOtp")]
    public async Task Confirm_ARefusedAttempt_ComparesNothing_AndTheLogNamesTheReasonAndTheAccount(string reason)
    {
        var user = TestHelpers.CreateUser(email: "a@b.com");
        ArrangeRefusedAttempt(ArrangeLiveCode(user), Error.Validation(reason));

        await CreateConfirmHandler().Handle(new ConfirmPublicDeletionCommand("a@b.com", "123456"), CancellationToken.None);

        _otpHasherMock.Verify(h => h.Verify(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        VerifyTheLogNames(user, reason);
    }

    private void VerifyTheLogNames(User user, string reason) =>
        _otpLoggerMock.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains(reason) && v.ToString()!.Contains(user.Id.ToString())),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);

    [Fact]
    public async Task Confirm_CountsTheAttempt_ThenCompares_ThenUsesTheCode()
    {
        var user = TestHelpers.CreateUser(email: "a@b.com");
        var live = ArrangeLiveCode(user);
        var acts = new List<string>();
        _verificationRepositoryMock
            .Setup(r => r.TryReserveAttemptAsync(live, WrongCodesPerDay, It.IsAny<CancellationToken>()))
            .Callback(() => acts.Add("counted")).ReturnsAsync(1);
        _otpHasherMock.Setup(h => h.Verify(user.Id.ToString(), "123456", "otp-hash"))
            .Callback(() => acts.Add("compared")).Returns(true);
        _verificationRepositoryMock
            .Setup(r => r.TryConsumeAsync(live.Id, It.IsAny<CancellationToken>()))
            .Callback(() => acts.Add("used")).ReturnsAsync(true);

        var result = await CreateConfirmHandler().Handle(
            new ConfirmPublicDeletionCommand("a@b.com", "123456"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        acts.Should().Equal("counted", "compared", "used");
    }

    [Fact]
    public async Task Confirm_StopsAtTheSettingsNumber()
    {
        var user = TestHelpers.CreateUser(email: "a@b.com");
        var live = ArrangeLiveCode(user);

        await CreateConfirmHandler().Handle(new ConfirmPublicDeletionCommand("a@b.com", "123456"), CancellationToken.None);

        _verificationRepositoryMock.Verify(
            r => r.TryReserveAttemptAsync(live, WrongCodesPerDay, It.IsAny<CancellationToken>()), Times.Once);
        _verificationRepositoryMock.Verify(
            r => r.TryReserveAttemptAsync(It.IsAny<AccountDeletionVerification>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Confirm_ValidOtp_SchedulesDeletionViaTheSharedPipeline()
    {
        var user = TestHelpers.CreateUser(email: "a@b.com");
        ArrangeLiveCode(user);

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
        ArrangeLiveCode(user);
        _requestRepositoryMock
            .Setup(r => r.GetActiveByUserIdAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccountDeletionRequest.Create(
                user.Id, AccountDeletionSource.InApp, TimeSpan.FromDays(30), "2026.07", user.Id));

        var result = await CreateConfirmHandler().Handle(
            new ConfirmPublicDeletionCommand("a@b.com", "123456"), CancellationToken.None);

        result.IsError.Should().BeFalse();
        VerifyNothingIsDeleted();
    }

    #region OI-326 B1: the sign-in allowance

    [Fact]
    public async Task Confirm_ARightCode_MarksTheSuccess_NamingItsAccount()
    {
        var user = TestHelpers.CreateUser(email: "a@b.com");
        ArrangeLiveCode(user);

        await CreateConfirmHandler().Handle(new ConfirmPublicDeletionCommand("a@b.com", "123456"), CancellationToken.None);

        _signInAllowance.SecretsAccepted.Should().Be(1);
        _signInAllowance.Proofs.Should().Equal(SignInProof.Account(user.Id));
    }

    [Fact]
    public async Task Confirm_AWrongCode_MarksNothing()
    {
        ArrangeLiveCode(TestHelpers.CreateUser(email: "a@b.com"), matches: false);

        await CreateConfirmHandler().Handle(new ConfirmPublicDeletionCommand("a@b.com", "123456"), CancellationToken.None);

        _signInAllowance.SecretsAccepted.Should().Be(0);
    }

    #endregion
}
