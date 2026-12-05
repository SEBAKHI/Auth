using Auth.Application.Features.Applications.CreateApplication;
using Auth.Application.Features.Applications.UpdateApplication;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Tests.ApplicationManagement.Commands;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Logging;
using ApplicationEntity = Auth.Domain.Entities.Application;

namespace Auth_API.Tests.ApplicationManagement.Delegation;

/// <summary>
/// OI-293 Part 2, U5 (A9, deviation 435 option (a)): setting an application's resource address for
/// the first time, or changing it, ends every session of the application, because a sign-in made
/// before it never named the address now required and the token endpoint accepts a refresh
/// without <c>resource</c>. Clearing it, saving it unchanged, or editing another field ends nothing.
/// </summary>
public class ResourceAddressEndsSessionsTests
{
    private const string Resource = "https://mcp.example.com/mcp";
    private const string OtherResource = "https://mcp2.example.com/mcp";

    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<ICredentialRevocationService> _revocation = new();
    private readonly Mock<MediatR.IPublisher> _publisher = new();
    private readonly Mock<IAuthorizationCodeRepository> _codes = new();
    private readonly Guid _admin = Guid.NewGuid();
    private readonly List<string> _calls = [];
    private CancellationToken _revocationToken;
    private CancellationToken _codesToken;

    public ResourceAddressEndsSessionsTests()
    {
        _revocation
            .Setup(c => c.TerminateApplicationSessionsAsync(
                It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, Guid? _, Guid? _, string _, CancellationToken ct) =>
            {
                _revocationToken = ct;
                _calls.Add("end sessions");
            })
            .ReturnsAsync(3);
        _codes
            .Setup(c => c.DeleteUnredeemedForApplicationAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, CancellationToken ct) =>
            {
                _codesToken = ct;
                _calls.Add("discard codes");
            })
            .ReturnsAsync(2);
    }

    private ApplicationEntity Stored(string? resourceUri, ApplicationAccessMode accessMode = ApplicationAccessMode.Everyone)
    {
        var application = TestHelpers.CreateApplication(code: "MCP", name: "MCP", accessMode: accessMode);
        application.LoadResourceUri(resourceUri);
        _applications.Setup(r => r.GetByIdAsync(application.Id, It.IsAny<CancellationToken>())).ReturnsAsync(application);
        _applications
            .Setup(r => r.IsResourceUriInUseAsync(It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        return application;
    }

    private async Task UpdateAsync(ApplicationEntity application, string? resourceUri, ApplicationAccessMode? accessMode = null)
    {
        var result = await HandleAsync(application, resourceUri, accessMode);

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
    }

    private async Task<ErrorOr.ErrorOr<Auth.Application.DTOs.ApplicationDto>> HandleAsync(
        ApplicationEntity application, string? resourceUri, ApplicationAccessMode? accessMode = null)
    {
        var permissions = new Mock<IPermissionRepository>();
        var handler = new UpdateApplicationCommandHandler(
            _applications.Object,
            _revocation.Object,
            _codes.Object,
            ApplicationTestImages.Composer(),
            new Auth.Application.Common.ApplicationRoleUsabilityCheck(new Mock<IRoleRepository>().Object, permissions.Object),
            new Auth.Application.Common.PermissionGrantGuard(permissions.Object),
            ApplicationTestImages.Guard(new Mock<IUploadedImageRepository>()),
            _publisher.Object,
            new Auth.Infrastructure.MediatRDomainEventDispatcher(Mock.Of<MediatR.IPublisher>()),
            new Mock<ILogger<UpdateApplicationCommandHandler>>().Object);

        using var cancellation = new CancellationTokenSource();
        return await handler.Handle(
            new UpdateApplicationCommand(application.Id, "MCP", ResourceUri: resourceUri, AccessMode: accessMode) { ModifiedBy = _admin },
            cancellation.Token);
    }

    private void EndedEverySession(ApplicationEntity application, string reason)
    {
        _revocation.Verify(
            c => c.TerminateApplicationSessionsAsync(application.Id, null, _admin, reason, It.IsAny<CancellationToken>()),
            Times.Once);
        _revocation.VerifyNoOtherCalls();
        _revocationToken.CanBeCanceled.Should().BeFalse("the application is saved; the client cannot cancel the revocation");

        if (reason == TokenRevocationReasons.ApplicationResourceChanged)
        {
            // REVIEW 191 F1: the unredeemed sign-in codes go first, so none issued before the save
            // can start a session after the sweep has passed.
            _codes.Verify(c => c.DeleteUnredeemedForApplicationAsync(application.Id, It.IsAny<CancellationToken>()), Times.Once);
            _calls.Should().Equal("discard codes", "end sessions");
            _codesToken.CanBeCanceled.Should().BeFalse("the application is saved; the client cannot cancel the discard");
        }
        else
        {
            _calls.Should().Equal("end sessions");
        }

        _codes.VerifyNoOtherCalls();
    }

    private void TouchedNothing()
    {
        _revocation.VerifyNoOtherCalls();
        _codes.VerifyNoOtherCalls();
        _calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Update_SettingTheAddressForTheFirstTime_EndsEverySession()
    {
        var application = Stored(null);

        await UpdateAsync(application, Resource);

        application.ResourceUri.Should().Be(Resource);
        EndedEverySession(application, TokenRevocationReasons.ApplicationResourceChanged);
    }

    [Fact]
    public async Task Update_ChangingTheAddress_EndsEverySession()
    {
        var application = Stored(Resource);

        await UpdateAsync(application, OtherResource);

        EndedEverySession(application, TokenRevocationReasons.ApplicationResourceChanged);
    }

    [Fact]
    public async Task Update_ChangingOnlyTheCase_IsAChange()
    {
        // The address is compared ordinally everywhere it is checked (P1 D2).
        var application = Stored(Resource);

        await UpdateAsync(application, Resource.Replace("mcp.example", "MCP.example", StringComparison.Ordinal));

        EndedEverySession(application, TokenRevocationReasons.ApplicationResourceChanged);
    }

    [Fact]
    public async Task Update_ClearingTheAddress_EndsNothing()
    {
        var application = Stored(Resource);

        await UpdateAsync(application, "");

        application.ResourceUri.Should().BeNull();
        TouchedNothing();
    }

    [Fact]
    public async Task Update_SavingTheAddressUnchanged_EndsNothing()
    {
        var application = Stored(Resource);

        await UpdateAsync(application, Resource);

        TouchedNothing();
    }

    [Fact]
    public async Task Update_OfAnotherField_EndsNothing()
    {
        // A body without the field leaves the address as it is.
        var application = Stored(Resource);

        await UpdateAsync(application, resourceUri: null);

        application.ResourceUri.Should().Be(Resource);
        TouchedNothing();
    }

    [Fact]
    public async Task Update_RestrictingAndChangingTheAddressAtOnce_EndsEverySessionOnce()
    {
        // The restriction already ends every session; the address change adds no second sweep.
        var application = Stored(null);
        _applications.Setup(r => r.HasActiveOrganizationsAsync(application.Id, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        await UpdateAsync(application, Resource, ApplicationAccessMode.Restricted);

        EndedEverySession(application, TokenRevocationReasons.ApplicationAccessRevoked);
    }

    [Fact]
    public async Task Update_WhenEndingTheSessionsFails_TheChangeIsAlreadyAudited()
    {
        // The save has committed; a failure while ending the sessions answers 500, but the audit
        // row of the address change is written first, so the change is never unrecorded.
        var application = Stored(null);
        _revocation
            .Setup(c => c.TerminateApplicationSessionsAsync(
                It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database unavailable"));

        var update = () => HandleAsync(application, Resource);

        await update.Should().ThrowAsync<InvalidOperationException>();
        _publisher.Verify(
            p => p.Publish(
                It.Is<Auth.Domain.Events.ApplicationRedirectUrisChangedEvent>(e => e.ResourceUri != null),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public void Create_EndsNothing_ItHasNoSessionsToEnd()
    {
        typeof(CreateApplicationCommandHandler).GetConstructors().Single().GetParameters()
            .Select(parameter => parameter.ParameterType)
            .Should().NotContain(typeof(ICredentialRevocationService), "a new application has no session to end");
    }
}
