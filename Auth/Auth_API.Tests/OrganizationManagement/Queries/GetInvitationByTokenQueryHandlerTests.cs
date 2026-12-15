using Auth.Application.Features.Organizations.GetInvitationByToken;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.ApplicationManagement.Commands;
using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth.Application.Interfaces;
using ErrorOr;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.OrganizationManagement.Queries;

/// <summary>
/// Unit tests for GetInvitationByTokenQueryHandler.
/// </summary>
public class GetInvitationByTokenQueryHandlerTests
{
    private readonly Mock<IOrganizationRepository> _orgRepoMock = new();
    private readonly Mock<IUserRepository> _userRepoMock = new();
    private readonly Mock<IRoleRepository> _roleRepoMock = new();
    private readonly FakeCredentialHasher _tokenKeyServiceMock = new();
    private readonly SignInAllowanceSpy _signInAllowance = new();
    private readonly Mock<IApplicationRepository> _applicationRepoMock = new();
    private readonly GetInvitationByTokenQueryHandler _handler;

    private const string Token = "cHJldmlldy10b2tlbi10aGF0LWlzLWxvbmctZW5vdWdo";

    public GetInvitationByTokenQueryHandlerTests()
    {
        // Identity hash - see the note in AcceptInvitationCommandHandlerTests.
        _tokenKeyServiceMock.MapAll(token => token);

        _handler = new GetInvitationByTokenQueryHandler(
            _orgRepoMock.Object,
            _userRepoMock.Object,
            _roleRepoMock.Object,
            _applicationRepoMock.Object,
            _tokenKeyServiceMock,
            ApplicationTestImages.Composer(),
            _signInAllowance,
            new Mock<ILogger<GetInvitationByTokenQueryHandler>>().Object);
    }

    private (OrganizationInvitation invitation, Organization org, Role role, User inviter) SetupValidInvitation(
        InvitationStatus status = InvitationStatus.Pending,
        DateTime? expiresAt = null,
        string? organizationLogoUrl = null,
        InvitationApplicationRole? applicationRole = null)
    {
        var orgId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var inviterId = Guid.NewGuid();

        var invitation = TestHelpers.CreateOrganizationInvitation(
            organizationId: orgId,
            email: "invited@example.com",
            roleId: roleId,
            token: Token,
            status: status,
            expiresAt: expiresAt,
            invitedBy: inviterId,
            applicationRole: applicationRole);
        var org = TestHelpers.CreateOrganization(id: orgId, name: "Test Org", isActive: true, logoUrl: organizationLogoUrl);
        var role = TestHelpers.CreateRole(id: roleId, name: "Member");
        var inviter = TestHelpers.CreateUser(id: inviterId, firstName: "John", lastName: "Doe");

        _orgRepoMock.Setup(r => r.GetInvitationByTokenHashAsync(FakeCredentialHasher.CandidatesOf(Token), It.IsAny<CancellationToken>())).ReturnsAsync(invitation);
        _orgRepoMock.Setup(r => r.GetByIdAsync(orgId, It.IsAny<CancellationToken>())).ReturnsAsync(org);
        _roleRepoMock.Setup(r => r.GetByIdAsync(roleId, It.IsAny<CancellationToken>())).ReturnsAsync(role);
        _userRepoMock.Setup(r => r.GetByIdAsync(inviterId, It.IsAny<CancellationToken>())).ReturnsAsync(inviter);

        return (invitation, org, role, inviter);
    }

    [Fact]
    public async Task Handle_ValidToken_ReturnsPreviewWithUserExistsFalse()
    {
        SetupValidInvitation();
        _userRepoMock
            .Setup(r => r.ExistsByEmailAsync("invited@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var result = await _handler.Handle(new GetInvitationByTokenQuery(Token), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.Email.Should().Be("invited@example.com");
        result.Value.OrganizationName.Should().Be("Test Org");
        result.Value.RoleName.Should().Be("Member");
        result.Value.InvitedByName.Should().Be("John Doe");
        result.Value.Status.Should().Be("Pending");
        result.Value.IsExpired.Should().BeFalse();
        result.Value.UserExists.Should().BeFalse();

        // A membership-only invitation names no application.
        result.Value.ApplicationName.Should().BeNull();
        result.Value.ApplicationLogoUrl.Should().BeNull();
        result.Value.ApplicationLogoUrlDark.Should().BeNull();
        result.Value.ApplicationRoleName.Should().BeNull();
        _applicationRepoMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Handle_InvitationWithAnApplicationRole_NamesTheApplicationAndTheRole()
    {
        // OI-192: the invitee sees where accepting takes them before they accept.
        var applicationId = Guid.NewGuid();
        var appRoleId = Guid.NewGuid();
        SetupValidInvitation(applicationRole: InvitationApplicationRole.From(applicationId, appRoleId));
        _applicationRepoMock
            .Setup(r => r.GetByIdAsync(applicationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateApplication(
                id: applicationId, code: "CRM", name: "Customer Desk",
                logoUrl: "crm.webp", logoUrlDark: "crm-dark.webp"));
        _roleRepoMock
            .Setup(r => r.GetByIdAsync(appRoleId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestHelpers.CreateRole(id: appRoleId, applicationId: applicationId, name: "Sales representative"));

        var result = await _handler.Handle(new GetInvitationByTokenQuery(Token), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.ApplicationName.Should().Be("Customer Desk");
        result.Value.ApplicationLogoUrl.Should().Be($"{ApplicationTestImages.PublicBaseUrl}/crm.webp");
        result.Value.ApplicationLogoUrlDark.Should().Be($"{ApplicationTestImages.PublicBaseUrl}/crm-dark.webp");
        result.Value.ApplicationRoleName.Should().Be("Sales representative");
    }

    [Fact]
    public async Task Handle_InvitationWhoseApplicationIsGone_NamesNoApplicationAndNoRole()
    {
        var applicationId = Guid.NewGuid();
        SetupValidInvitation(applicationRole: InvitationApplicationRole.From(applicationId, Guid.NewGuid()));
        _applicationRepoMock
            .Setup(r => r.GetByIdAsync(applicationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Auth.Domain.Entities.Application?)null);

        var result = await _handler.Handle(new GetInvitationByTokenQuery(Token), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.ApplicationName.Should().BeNull();
        result.Value.ApplicationRoleName.Should().BeNull();
    }

    [Fact]
    public async Task Handle_OrganizationWithUploadedLogoKey_ReturnsComposedOrganizationLogoUrl()
    {
        // The anonymous invitation page renders on the accounts origin: a bare
        // storage key would resolve against the wrong host.
        SetupValidInvitation(organizationLogoUrl: "acme.webp");

        var result = await _handler.Handle(new GetInvitationByTokenQuery(Token), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.OrganizationLogoUrl.Should().Be($"{ApplicationTestImages.PublicBaseUrl}/acme.webp");
    }

    [Fact]
    public async Task Handle_OrganizationWithoutLogo_ReturnsNullOrganizationLogoUrl()
    {
        SetupValidInvitation();

        var result = await _handler.Handle(new GetInvitationByTokenQuery(Token), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.OrganizationLogoUrl.Should().BeNull();
    }

    [Fact]
    public async Task Handle_UserWithInvitedEmailExists_SetsUserExistsTrue()
    {
        SetupValidInvitation();
        _userRepoMock
            .Setup(r => r.ExistsByEmailAsync("invited@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await _handler.Handle(new GetInvitationByTokenQuery(Token), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.UserExists.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_UnknownToken_ReturnsNotFound()
    {
        _orgRepoMock
            .Setup(r => r.GetInvitationByTokenHashAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((OrganizationInvitation?)null);

        var result = await _handler.Handle(new GetInvitationByTokenQuery("garbage"), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Type.Should().Be(ErrorType.NotFound);
    }

    [Fact]
    public async Task Handle_ExpiredInvitation_ReturnsPreviewWithIsExpiredTrue()
    {
        SetupValidInvitation(expiresAt: DateTime.UtcNow.AddDays(-1));

        var result = await _handler.Handle(new GetInvitationByTokenQuery(Token), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.IsExpired.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_AcceptedInvitation_ReturnsPreviewWithAcceptedStatus()
    {
        SetupValidInvitation(status: InvitationStatus.Accepted);

        var result = await _handler.Handle(new GetInvitationByTokenQuery(Token), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.Status.Should().Be("Accepted");
    }

    #region OI-326 B1: the sign-in allowance

    /// <summary>
    /// Deviation 470 (b): a preview signs nobody in, so its success takes from the invitation's own
    /// window, keyed on the invitation's id: never its token, never the invited address.
    /// </summary>
    [Fact]
    public async Task Handle_ATokenThatNamesAnInvitation_MarksTheSuccess_NamingTheInvitation_NeverItsToken()
    {
        var (invitation, _, _, _) = SetupValidInvitation();

        (await _handler.Handle(new GetInvitationByTokenQuery(Token), CancellationToken.None)).IsError.Should().BeFalse();

        _signInAllowance.SecretsAccepted.Should().Be(1);
        _signInAllowance.Proofs.Should().Equal(SignInProof.Invitation(invitation.Id));
        _signInAllowance.Proofs.Single().Key.Should().Be($"invitation:{invitation.Id:D}")
            .And.NotContain(Token).And.NotContainEquivalentOf("invited@example.com");
    }

    [Fact]
    public async Task Handle_AnUnknownToken_MarksNothing()
    {
        _orgRepoMock
            .Setup(r => r.GetInvitationByTokenHashAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((OrganizationInvitation?)null);

        (await _handler.Handle(new GetInvitationByTokenQuery(Token), CancellationToken.None)).IsError.Should().BeTrue();

        _signInAllowance.SecretsAccepted.Should().Be(0);
    }

    #endregion
}
