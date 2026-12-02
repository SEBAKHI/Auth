using System.Security.Claims;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.MachineKeys.CreateMachineKey;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Infrastructure.Security;
using Auth_API.Modules.ApplicationManagement.Contracts;
using Auth_API.Modules.ApplicationManagement.Controllers;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.ApplicationManagement.Delegation;

/// <summary>
/// OI-293 Part 2, U1 (A2): a delegation key is created only by a caller who holds
/// <c>apikeys:create</c> (the endpoint's gate) and <c>applications:update</c> (read from the
/// caller's token by the endpoint). Machine and sign-in keys are unchanged.
/// </summary>
public class DelegationKeyGateTests
{
    private const string BaseUrl = "https://auth.example.com";

    private readonly Application _application = TestHelpers.CreateApplication(code: "assistant");
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IApplicationMachineKeyRepository> _keys = new();
    private readonly Mock<IPublisher> _publisher = new();
    private ApplicationMachineKey? _stored;

    public DelegationKeyGateTests()
    {
        _applications.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => id == _application.Id ? _application : null);
        _keys.Setup(r => r.TryCreateAsync(It.IsAny<ApplicationMachineKey>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback<ApplicationMachineKey, int, CancellationToken>((key, _, _) => _stored = key)
            .ReturnsAsync(MachineKeyCreateOutcome.Created);
    }

    private Task<ErrorOr<CreateMachineKeyResponse>> CreateAsync(MachineKeyPurpose purpose, bool mayUpdateApplications) =>
        new CreateMachineKeyCommandHandler(
                _applications.Object,
                _keys.Object,
                new MachineKeyMaterial(),
                _publisher.Object,
                TimeProvider.System,
                TestHelpers.CreateOptions(new JwtSettings { Issuer = BaseUrl }),
                NullLogger<CreateMachineKeyCommandHandler>.Instance)
            .Handle(
                new CreateMachineKeyCommand(_application.Id, "assistant server", null, BaseUrl, purpose)
                {
                    CreatedBy = Guid.NewGuid(),
                    CallerMayUpdateApplications = mayUpdateApplications
                },
                CancellationToken.None);

    [Fact]
    public async Task Handle_DelegationKey_WithBothPermissions_StoresPurposeThree()
    {
        var result = await CreateAsync(MachineKeyPurpose.Delegation, mayUpdateApplications: true);

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
        result.Value.Purpose.Should().Be(MachineKeyPurpose.Delegation);
        _stored!.Purpose.Should().Be(MachineKeyPurpose.Delegation);
        ((byte)_stored.Purpose).Should().Be(3, "the column stores the number");
        _publisher.Verify(p => p.Publish(
            It.Is<MachineKeyCreatedEvent>(e => e.Purpose == MachineKeyPurpose.Delegation), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_DelegationKey_WithApiKeysCreateAlone_IsPermissionDenied_AndStoresNothing()
    {
        var result = await CreateAsync(MachineKeyPurpose.Delegation, mayUpdateApplications: false);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("Auth.PermissionDenied");
        result.FirstError.Type.Should().Be(ErrorType.Forbidden, "the published status of Auth.PermissionDenied is 403");
        _keys.Verify(r => r.TryCreateAsync(It.IsAny<ApplicationMachineKey>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        _applications.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never,
            "refused before anything is read or generated");
        _publisher.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(MachineKeyPurpose.Machine)]
    [InlineData(MachineKeyPurpose.SignIn)]
    public async Task Handle_MachineOrSignInKey_WithoutApplicationsUpdate_IsCreatedAsBefore(MachineKeyPurpose purpose)
    {
        var result = await CreateAsync(purpose, mayUpdateApplications: false);

        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Code : null);
        _stored!.Purpose.Should().Be(purpose);
    }

    [Fact]
    public void PermissionDenied_IsPublishedAs403()
    {
        PublishedErrorCodesStatus("Auth.PermissionDenied").Should().Be(403);
    }

    private static int PublishedErrorCodesStatus(string code) =>
        Auth_API.Tests.ErrorContract.PublishedErrorCodes.All[code].Status;

    // --- the endpoint reads the second permission from the caller's token, never from the body ---

    private static async Task<CreateMachineKeyCommand> SentByControllerFor(params string[] permissions)
    {
        CreateMachineKeyCommand? sent = null;
        var sender = new Mock<ISender>();
        sender.Setup(s => s.Send(It.IsAny<CreateMachineKeyCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<CreateMachineKeyResponse>>, CancellationToken>((command, _) => sent = (CreateMachineKeyCommand)command)
            .ReturnsAsync((ErrorOr<CreateMachineKeyResponse>)new CreateMachineKeyResponse { Id = Guid.NewGuid(), Kid = "kid" });

        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim("sub", Guid.NewGuid().ToString()),
                    .. permissions.Select(permission => new Claim(JwtClaimNames.Permissions, permission)),
                ],
                "test"))
        };
        httpContext.Request.Scheme = "https";
        httpContext.Request.Host = new HostString("auth.example.com");
        var controller = new ApplicationMachineKeysController(
            sender.Object, TestHelpers.CreateOptions(new IdentityProviderSettings()))
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };

        await controller.CreateMachineKey(
            Guid.NewGuid(), new CreateMachineKeyRequest { Purpose = MachineKeyPurpose.Delegation }, CancellationToken.None);

        return sent!;
    }

    [Fact]
    public async Task CreateMachineKey_CallerWithApplicationsUpdate_SendsTheFlagSet()
    {
        var sent = await SentByControllerFor(PermissionCodes.ApiKeys.Create, PermissionCodes.Applications.Update);

        sent.Purpose.Should().Be(MachineKeyPurpose.Delegation);
        sent.CallerMayUpdateApplications.Should().BeTrue();
    }

    [Fact]
    public async Task CreateMachineKey_CallerWithApplicationsWildcard_SendsTheFlagSet()
    {
        // The same wildcard semantics as [RequirePermission].
        (await SentByControllerFor(PermissionCodes.ApiKeys.Create, "applications:*")).CallerMayUpdateApplications.Should().BeTrue();
    }

    [Fact]
    public async Task CreateMachineKey_CallerWithApiKeysCreateAlone_SendsTheFlagCleared()
    {
        (await SentByControllerFor(PermissionCodes.ApiKeys.Create, PermissionCodes.Applications.Read))
            .CallerMayUpdateApplications.Should().BeFalse();
    }

    [Fact]
    public void TheFlag_IsNoMemberOfTheRequestBody()
    {
        typeof(CreateMachineKeyRequest).GetProperties().Select(property => property.Name)
            .Should().NotContain(name => name.Contains("Applications", StringComparison.OrdinalIgnoreCase),
                "the flag comes from the caller's token, never from what the caller sends");
    }
}
