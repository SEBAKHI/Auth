using Auth.Application.Configuration;
using Auth.Application.Features.AccountDeletion.Common;
using Auth.Application.Features.AccountDeletion.RequestAccountDeletion;
using Auth.Application.Features.Users.Common;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auth_API.Tests.AccountDeletion;

/// <summary>
/// Unit tests for the in-app deletion request: mandatory fresh
/// re-authentication by emailed code — the same single factor for every
/// account, whether or not it has a password.
/// </summary>
public class RequestAccountDeletionCommandHandlerTests
{
    private const string OtpHash = "otp-hash";
    private const string ValidOtp = "123456";

    private readonly Mock<IUserRepository> _userRepositoryMock = new();
    private readonly Mock<IAccountDeletionRequestRepository> _requestRepositoryMock = new();
    private readonly Mock<IOrganizationRepository> _organizationRepositoryMock = new();
    private readonly Mock<ICredentialRevocationService> _credentialRevocationMock = new();
    private readonly Mock<IAccountDeletionVerificationRepository> _verificationRepositoryMock = new();
    private readonly Mock<INotificationService> _notificationServiceMock = new();
    private readonly Mock<IOtpHasher> _otpHasherMock = new();
    private readonly EmailSettings _emailSettings = new();
    private readonly Mock<IAccountAuthorityChange> _change;
    private readonly RequestAccountDeletionCommandHandler _handler;

    public RequestAccountDeletionCommandHandlerTests()
    {
        _organizationRepositoryMock
            .Setup(r => r.GetByOwnerAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Organization>());
        _requestRepositoryMock
            .Setup(r => r.TryCreateAsync(It.IsAny<AccountDeletionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _change = _userRepositoryMock.SetupAuthorityChange();

        var settings = TestHelpers.CreateOptions(new AccountDeletionSettings());
        var requestor = new AccountDeletionRequestor(
            _requestRepositoryMock.Object,
            _userRepositoryMock.Object,
            AccountRules.Policy(users: _userRepositoryMock),
            new OwnedOrganizationDeletionGuard(
                _organizationRepositoryMock.Object,
                Mock.Of<IPublisher>(),
                new Mock<ILogger<OwnedOrganizationDeletionGuard>>().Object),
            _credentialRevocationMock.Object,
            new Mock<IPublisher>().Object,
            settings,
            new Mock<ILogger<AccountDeletionRequestor>>().Object);
        var otpService = new DeletionOtpService(
            _verificationRepositoryMock.Object,
            _notificationServiceMock.Object,
            new Mock<IOtpGenerator>().Object,
            _otpHasherMock.Object,
            settings,
            TestHelpers.CreateOptions(_emailSettings),
            new Mock<IEnvironmentInfo>().Object,
            new Mock<ILogger<DeletionOtpService>>().Object);

        _handler = new RequestAccountDeletionCommandHandler(
            _userRepositoryMock.Object, otpService, requestor);
    }

    [Fact]
    public async Task Handle_ValidOtp_SchedulesDeletionAndReturnsGraceDeadline()
    {
        var user = TestHelpers.CreateUser(passwordHash: null);
        var verification = ArrangeOutstandingCode(user, matches: true);

        var result = await _handler.Handle(
            new RequestAccountDeletionCommand(user.Id, ValidOtp), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.GraceEndsAtUtc.Should().BeCloseTo(DateTime.UtcNow.AddDays(30), TimeSpan.FromMinutes(1));
        _change.Verify(c => c.DeleteAsync(user.Id, It.IsAny<CancellationToken>()), Times.Once);
        _verificationRepositoryMock.Verify(
            r => r.TryConsumeAsync(verification.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(12, 24)]
    // A number below the five tries of one code counts as five.
    [InlineData(1, 10)]
    public async Task Handle_InsideTheApp_StopsAtTwiceTheNumberOfThePublicPage(int setting, int enforced)
    {
        // OI-346: both count on the same account, and the page stops at the number itself. So what strangers enter
        // there never uses up the part of a person who is signed in, and a session alone has an end as well.
        _emailSettings.MaxWrongCodesPerDay = setting;
        var user = TestHelpers.CreateUser();
        var verification = ArrangeOutstandingCode(user, matches: true);

        await _handler.Handle(new RequestAccountDeletionCommand(user.Id, ValidOtp), CancellationToken.None);

        _verificationRepositoryMock.Verify(
            r => r.TryReserveAttemptAsync(verification, enforced, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_AnAttemptThatIsRefused_ComparesNothingAndDeletesNothing()
    {
        var user = TestHelpers.CreateUser();
        var verification = ArrangeOutstandingCode(user, matches: true);
        _verificationRepositoryMock
            .Setup(r => r.TryReserveAttemptAsync(verification, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(EmailVerificationErrors.WrongCodeLimitReached);

        var result = await _handler.Handle(new RequestAccountDeletionCommand(user.Id, ValidOtp), CancellationToken.None);

        result.FirstError.Should().Be(AccountDeletionErrors.InvalidOtp);
        _otpHasherMock.Verify(h => h.Verify(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _change.Verify(c => c.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_ACodeAnotherRequestUsed_DeletesNothing()
    {
        // Of two right codes arriving together, only the one that uses the row goes on.
        var user = TestHelpers.CreateUser();
        var verification = ArrangeOutstandingCode(user, matches: true);
        _verificationRepositoryMock
            .Setup(r => r.TryConsumeAsync(verification.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var result = await _handler.Handle(new RequestAccountDeletionCommand(user.Id, ValidOtp), CancellationToken.None);

        result.FirstError.Should().Be(AccountDeletionErrors.InvalidOtp);
        _change.Verify(c => c.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_AccountWithPassword_ConfirmsWithTheEmailedCodeAndIsNeverAskedForItsPassword()
    {
        // The whole point of the unified flow: holding a password no longer
        // changes the factor, so an external-only account and a password
        // account travel the exact same path.
        var user = TestHelpers.CreateUser();
        ArrangeOutstandingCode(user, matches: true);

        var result = await _handler.Handle(
            new RequestAccountDeletionCommand(user.Id, ValidOtp), CancellationToken.None);

        result.IsError.Should().BeFalse();
        _change.Verify(c => c.DeleteAsync(user.Id, It.IsAny<CancellationToken>()), Times.Once);
        _otpHasherMock.Verify(
            h => h.Verify(It.IsAny<string>(), It.IsAny<string>(), user.PasswordHash!), Times.Never,
            "the stored password hash must never be consulted by the deletion flow");
    }

    [Fact]
    public async Task Handle_WrongOtp_RefusesGenericallyWithoutSideEffects()
    {
        var user = TestHelpers.CreateUser();
        var verification = ArrangeOutstandingCode(user, matches: false);

        var result = await _handler.Handle(
            new RequestAccountDeletionCommand(user.Id, "000000"), CancellationToken.None);

        result.FirstError.Should().Be(AccountDeletionErrors.InvalidOtp);
        _verificationRepositoryMock.Verify(
            r => r.TryReserveAttemptAsync(verification, It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
        _verificationRepositoryMock.Verify(
            r => r.TryConsumeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never,
            "the attempt stays counted: only the use of a right code gives it back");
        _change.Verify(c => c.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_NoOutstandingCode_RefusesWithoutSideEffects()
    {
        // A session alone is not re-authentication: without a code that was
        // delivered to the mailbox there is nothing to verify.
        var user = TestHelpers.CreateUser();
        _userRepositoryMock.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _verificationRepositoryMock
            .Setup(r => r.GetLiveAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync((AccountDeletionVerification?)null);

        var result = await _handler.Handle(
            new RequestAccountDeletionCommand(user.Id, ValidOtp), CancellationToken.None);

        result.FirstError.Should().Be(AccountDeletionErrors.InvalidOtp);
        _change.Verify(c => c.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_OwnedOrganizationBlocksDeletion_RefusesBeforeSpendingTheCode()
    {
        // The conflict is deterministic and knowable up front, so discovering
        // it must not cost the user their single-use code.
        var user = TestHelpers.CreateUser();
        ArrangeOutstandingCode(user, matches: true);
        var organization = TestHelpers.CreateOrganization(ownerId: user.Id);
        _organizationRepositoryMock
            .Setup(r => r.GetByOwnerAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Organization> { organization });
        _organizationRepositoryMock
            .Setup(r => r.GetMemberCountsAsync(It.IsAny<List<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, int> { [organization.Id] = 3 });

        var result = await _handler.Handle(
            new RequestAccountDeletionCommand(user.Id, ValidOtp), CancellationToken.None);

        result.IsError.Should().BeTrue();
        _verificationRepositoryMock.Verify(
            r => r.TryReserveAttemptAsync(It.IsAny<AccountDeletionVerification>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _verificationRepositoryMock.Verify(
            r => r.TryConsumeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _change.Verify(c => c.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>Arranges the user lookup plus an outstanding code that does (or does not) match.</summary>
    private AccountDeletionVerification ArrangeOutstandingCode(User user, bool matches)
    {
        _userRepositoryMock.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);

        var verification = AccountDeletionVerification.Create(user.Id, user.Email, OtpHash);
        _verificationRepositoryMock
            .Setup(r => r.GetLiveAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(verification);
        _verificationRepositoryMock
            .Setup(r => r.TryReserveAttemptAsync(verification, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);
        _otpHasherMock
            .Setup(h => h.Verify(user.Id.ToString(), It.IsAny<string>(), OtpHash))
            .Returns(matches);
        _verificationRepositoryMock
            .Setup(r => r.TryConsumeAsync(verification.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        return verification;
    }
}
