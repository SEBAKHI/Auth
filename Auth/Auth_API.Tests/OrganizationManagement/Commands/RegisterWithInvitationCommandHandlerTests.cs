using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Organizations.AcceptInvitation;
using Auth.Application.Features.Organizations.RegisterWithInvitation;
using Auth.Application.Interfaces;
using Auth.Application.Validators;
using Auth_API.Tests.Helpers;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging;
using Auth.Domain.ValueObjects;

namespace Auth_API.Tests.OrganizationManagement.Commands;

/// <summary>
/// Unit tests for RegisterWithInvitationCommandHandler.
/// </summary>
public class RegisterWithInvitationCommandHandlerTests
{
    private readonly Mock<IUserRepository> _userRepoMock = new();
    private readonly Mock<IOrganizationRepository> _orgRepoMock = new();
    private readonly Mock<IPasswordHasher> _passwordHasherMock = new();
    private readonly Mock<IMediator> _mediatorMock = new();
    private readonly Mock<IDomainEventDispatcher> _eventDispatcherMock = new();
    private readonly FakeCredentialHasher _tokenKeyServiceMock = new();
    private readonly SignInAllowanceSpy _signInAllowance = new();

    private readonly PasswordValidator _passwordValidator;
    private readonly RegisterWithInvitationCommandHandler _handler;

    private const string Token = "aW52aXRlLXJlZ2lzdGVyLXRva2VuLWxvbmctZW5vdWdo";

    public RegisterWithInvitationCommandHandlerTests()
    {
        // Identity hash - see the note in AcceptInvitationCommandHandlerTests.
        _tokenKeyServiceMock.MapAll(token => token);

        var passwordSettings = TestHelpers.CreatePasswordSettings();
        var passwordValidator = new PasswordValidator(TestHelpers.CreateOptions(passwordSettings));

        _passwordHasherMock
            .Setup(h => h.HashPassword(It.IsAny<string>()))
            .Returns("hashed-password");

        _mediatorMock
            .Setup(m => m.Send(It.IsAny<AcceptInvitationCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new InvitationAcceptResultDto
            {
                Success = true,
                OrganizationName = "Test Org",
                RoleName = "Member",
                Message = "Successfully joined the organization."
            });

        _passwordValidator = passwordValidator;
        _handler = CreateHandler(new RegistrationSettings());
    }

    private RegisterWithInvitationCommandHandler CreateHandler(RegistrationSettings settings, EmailSettings? email = null)
    {
        return new RegisterWithInvitationCommandHandler(
            _userRepoMock.Object,
            _orgRepoMock.Object,
            _passwordHasherMock.Object,
            _passwordValidator,
            TestHelpers.CreatePassingBreachEvaluator(),
            TestHelpers.CreatePassingReservationGuard(),
            _mediatorMock.Object,
            _eventDispatcherMock.Object,
            new Mock<IPendingRegistrationConsumer>().Object,
            _tokenKeyServiceMock,
            TestHelpers.CreateOptions(settings),
            TestHelpers.CreateOptions(email ?? new EmailSettings()),
            _signInAllowance,
            new Mock<ILogger<RegisterWithInvitationCommandHandler>>().Object);
    }

    private static RegisterWithInvitationCommand CreateCommand(string password = "ValidPass1!")
        => new(Token, password, "Jane", "Doe");

    private OrganizationInvitation SetupInvitation(
        InvitationStatus status = InvitationStatus.Pending,
        DateTime? expiresAt = null,
        bool orgActive = true,
        bool userExists = false)
    {
        var orgId = Guid.NewGuid();
        var invitation = TestHelpers.CreateOrganizationInvitation(
            organizationId: orgId,
            email: "invitee@example.com",
            token: Token,
            status: status,
            expiresAt: expiresAt);
        var org = TestHelpers.CreateOrganization(id: orgId, name: "Test Org", isActive: orgActive);

        _orgRepoMock.Setup(r => r.GetInvitationByTokenHashAsync(FakeCredentialHasher.CandidatesOf(Token), It.IsAny<CancellationToken>())).ReturnsAsync(invitation);
        _orgRepoMock.Setup(r => r.GetByIdAsync(orgId, It.IsAny<CancellationToken>())).ReturnsAsync(org);
        _userRepoMock
            .Setup(r => r.ExistsByEmailAsync("invitee@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(userExists);

        return invitation;
    }

    [Fact]
    public async Task Handle_ValidData_CreatesConfirmedUserAndAcceptsInvitation()
    {
        SetupInvitation();

        User? createdUser = null;
        _userRepoMock
            .Setup(r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()))
            .Callback<User, CancellationToken>((u, _) => createdUser = u);

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.Email.Should().Be("invitee@example.com");
        result.Value.OrganizationName.Should().Be("Test Org");
        result.Value.RoleName.Should().Be("Member");

        createdUser.Should().NotBeNull();
        createdUser!.Email.Value.Should().Be("invitee@example.com");
        createdUser.EmailConfirmed.Should().BeTrue("token possession proves mailbox ownership");

        _mediatorMock.Verify(m => m.Send(
            It.Is<AcceptInvitationCommand>(c => c.Token == Token && c.AcceptedBy == createdUser.Id),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(InvitationApplicationRoleOutcome.Applied, "https://crm.example.com/signin/start?iss=https%3A%2F%2Fid.example.com")]
    [InlineData(InvitationApplicationRoleOutcome.AlreadyHeld, "https://crm.example.com/signin/start?iss=https%3A%2F%2Fid.example.com")]
    [InlineData(InvitationApplicationRoleOutcome.Dropped, null)]
    public async Task Handle_ValidData_ReturnsTheAcceptancesOwnResult(
        InvitationApplicationRoleOutcome outcome, string? launchUrl)
    {
        // OI-192: the acceptance the registration ran through (the same handler, so the same
        // outcome recorded) is what the page sends the new account on with.
        SetupInvitation();
        var organizationId = Guid.NewGuid();
        var application = new InvitationApplicationDto { Code = "CRM", Name = "Customer Desk" };
        _mediatorMock
            .Setup(m => m.Send(It.IsAny<AcceptInvitationCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new InvitationAcceptResultDto
            {
                Success = true,
                OrganizationId = organizationId,
                OrganizationName = "Test Org",
                RoleName = "Member",
                ApplicationRoleOutcome = outcome,
                Application = application,
                LaunchUrl = launchUrl
            });

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.OrganizationId.Should().Be(organizationId);
        result.Value.ApplicationRoleOutcome.Should().Be(outcome);
        result.Value.Application.Should().BeSameAs(application);
        result.Value.LaunchUrl.Should().Be(launchUrl);
    }

    [Fact]
    public async Task Handle_InvitationWithoutAnApplicationRole_ReturnsNoOutcomeAndNoLaunch()
    {
        SetupInvitation();

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.ApplicationRoleOutcome.Should().BeNull();
        result.Value.Application.Should().BeNull();
        result.Value.LaunchUrl.Should().BeNull();
    }

    [Fact]
    public async Task Handle_ExistingUserWithInvitedEmail_ReturnsDuplicateEmailError()
    {
        SetupInvitation(userExists: true);

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Type.Should().Be(ErrorType.Conflict);
        _userRepoMock.Verify(r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_UnknownToken_ReturnsNotFound()
    {
        _orgRepoMock
            .Setup(r => r.GetInvitationByTokenHashAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((OrganizationInvitation?)null);

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Type.Should().Be(ErrorType.NotFound);
    }

    [Fact]
    public async Task Handle_ExpiredInvitation_ReturnsErrorAndMarksExpired()
    {
        var invitation = SetupInvitation(expiresAt: DateTime.UtcNow.AddDays(-1));

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("Organization.InvitationExpired");
        invitation.Status.Should().Be(InvitationStatus.Expired);
        _userRepoMock.Verify(r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(InvitationStatus.Accepted)]
    [InlineData(InvitationStatus.Declined)]
    [InlineData(InvitationStatus.Cancelled)]
    public async Task Handle_NonPendingInvitation_ReturnsErrorWithoutCreatingUser(InvitationStatus status)
    {
        SetupInvitation(status: status);

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeTrue();
        _userRepoMock.Verify(r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_InactiveOrganization_ReturnsErrorWithoutCreatingUser()
    {
        SetupInvitation(orgActive: false);

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("Organization.Inactive");
        _userRepoMock.Verify(r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WeakPassword_ReturnsValidationErrorWithoutCreatingUser()
    {
        SetupInvitation();

        var result = await _handler.Handle(CreateCommand(password: "weak"), CancellationToken.None);

        result.IsError.Should().BeTrue();
        _userRepoMock.Verify(r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_AcceptFails_ReturnsAcceptErrors()
    {
        SetupInvitation();
        _mediatorMock
            .Setup(m => m.Send(It.IsAny<AcceptInvitationCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Error.Conflict(code: "Organization.InvitationAlreadyAccepted", description: "Already accepted."));

        var result = await _handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("Organization.InvitationAlreadyAccepted");
        // The user account was still created and can sign in to accept manually
        _userRepoMock.Verify(r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    #region The third registration door

    /// <summary>
    /// The console reported both registration doors closed while this one, which
    /// creates an account with the address already confirmed, stayed open and was
    /// not mentioned.
    /// </summary>
    [Fact]
    public async Task Handle_WhenInvitationRegistrationIsClosed_RefusesBeforeLookingUpTheToken()
    {
        var handler = CreateHandler(new RegistrationSettings { AllowInvitationRegistration = false });

        var result = await handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("User.InvitationRegistrationClosed");

        _orgRepoMock.Verify(
            r => r.GetInvitationByTokenHashAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "a closed server that answered differently for a real token and an invented one "
            + "would be an oracle for whether a token is valid");
        _userRepoMock.Verify(
            r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_WhenTheOtherTwoDoorsAreClosed_InvitationsStillWork()
    {
        // The switches are separate because closing one usually means preferring
        // another: a deployment that shuts public sign-up commonly wants accounts
        // to arrive by invitation instead.
        SetupInvitation();

        var handler = CreateHandler(new RegistrationSettings
        {
            AllowSelfRegistration = false,
            AllowExternalProvisioning = false
        });

        var result = await handler.Handle(CreateCommand(), CancellationToken.None);

        result.IsError.Should().BeFalse();
    }

    #endregion

    #region OI-215 (V8): the Registration switches reach the invitation door

    [Fact]
    public async Task Handle_WithBothSwitchesOff_CreatesAnAccountWithoutAPasswordOrAName()
    {
        SetupInvitation();
        User? createdUser = null;
        _userRepoMock
            .Setup(r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()))
            .Callback<User, CancellationToken>((u, _) => createdUser = u);
        var handler = CreateHandler(new RegistrationSettings { PasswordAtSignUp = false, NameAtSignUp = false });

        var result = await handler.Handle(new RegisterWithInvitationCommand(Token, null, null, null), CancellationToken.None);

        result.IsError.Should().BeFalse();
        createdUser!.PasswordHash.Should().BeNull("it signs in by emailed code, whose session records the first factor");
        createdUser.NameToShow.Should().Be("invitee@example.com");
        _passwordHasherMock.Verify(h => h.HashPassword(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WithTheSwitchesOn_RefusesAMissingPasswordAndName_BeforeCreatingAnything()
    {
        SetupInvitation();

        var result = await _handler.Handle(new RegisterWithInvitationCommand(Token, null, null, null), CancellationToken.None);

        result.Errors.Select(e => e.Code).Should().Equal(
            PasswordErrors.Required.Code, UserErrors.FirstNameRequired.Code, UserErrors.LastNameRequired.Code);
        _userRepoMock.Verify(r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WithThePasswordSwitchOffButEmailOff_StillRequiresAPassword()
    {
        SetupInvitation();
        var handler = CreateHandler(new RegistrationSettings { PasswordAtSignUp = false }, new EmailSettings { Enabled = false });

        var result = await handler.Handle(new RegisterWithInvitationCommand(Token, null, "Jane", "Doe"), CancellationToken.None);

        result.FirstError.Code.Should().Be(PasswordErrors.Required.Code);
        _userRepoMock.Verify(r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    #endregion

    #region OI-326 B1: the sign-in allowance

    [Fact]
    public async Task Handle_TheAccountIsCreated_MarksTheSuccess()
    {
        SetupInvitation();

        (await _handler.Handle(CreateCommand(), CancellationToken.None)).IsError.Should().BeFalse();

        _signInAllowance.SecretsAccepted.Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Handle_NoAccountCreated_MarksNothing(bool knownToken)
    {
        if (knownToken)
        {
            SetupInvitation(userExists: true);
        }
        else
        {
            _orgRepoMock
                .Setup(r => r.GetInvitationByTokenHashAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((OrganizationInvitation?)null);
        }

        (await _handler.Handle(CreateCommand(), CancellationToken.None)).IsError.Should().BeTrue();

        _signInAllowance.SecretsAccepted.Should().Be(0, "only a created account gives the place back");
    }

    #endregion
}
