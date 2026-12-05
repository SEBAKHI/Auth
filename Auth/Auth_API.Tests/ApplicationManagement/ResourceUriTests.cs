using Auth.Application.DTOs;
using Auth.Application.Features.Applications.CreateApplication;
using Auth.Application.Features.Applications.GetApplicationById;
using Auth.Application.Features.Applications.UpdateApplication;
using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Tests.ApplicationManagement.Commands;
using Auth_API.Tests.ErrorContract;
using Auth_API.Tests.Helpers;
using ErrorOr;
using Microsoft.Extensions.Logging;
using ApplicationEntity = Auth.Domain.Entities.Application;

namespace Auth_API.Tests.ApplicationManagement;

/// <summary>
/// OI-293 P1, U1 and U7: an application's resource address (RFC 8707), which a sign-in for it must
/// then name exactly. Its format is the back-channel logout address's rule under its own code;
/// create, update and get carry it; null on update leaves it, the empty string clears it; an address
/// another application has is refused with a conflict before the write; a change is audited in the
/// redirect allowlists' row. The entity's two admission rules (authorize strict, token lenient) are
/// pinned here too.
/// </summary>
public class ResourceUriTests
{
    private const string Resource = "https://mcp.example.test/mcp";

    public static TheoryData<string> AcceptedUris => new()
    {
        Resource,
        "http://localhost:8080/mcp",
        "http://127.0.0.1:8080/mcp",
        "http://[::1]:8080/mcp",
        "https://mcp.example.test/mcp?tenant=a",
        "  https://mcp.example.test/mcp  ",              // padded input is trimmed
        "https://mcp.example.test/" + new string('a', 475), // exactly 500 characters
    };

    [Fact]
    public void AcceptedUris_HasCases() => AcceptedUris.Count.Should().BeGreaterThan(0);

    [Theory]
    [MemberData(nameof(AcceptedUris))]
    public void Validate_CreateAndUpdateWithAnAcceptedUri_AreValid(string uri)
    {
        new CreateApplicationCommandValidator().Validate(
            new CreateApplicationCommand("MCP", "MCP", ResourceUri: uri)).IsValid.Should().BeTrue();
        new UpdateApplicationCommandValidator().Validate(
            new UpdateApplicationCommand(Guid.NewGuid(), "MCP", ResourceUri: uri)).IsValid.Should().BeTrue();
    }

    public static TheoryData<string> RefusedUris => new()
    {
        "http://mcp.example.test",                       // http off loopback
        "http://mcp.example.test/mcp",
        "/mcp",                                          // relative
        "mcp.example.test/mcp",                          // no scheme
        Resource + "#frag",                              // fragment (RFC 8707 §2)
        Resource + "#",
        "https://user:secret@mcp.example.test/mcp",      // user information
        "https://mcp.example.test/mcpé",                   // not printable ASCII
        "https://mcp.example.test/" + new string('a', 476), // 501 characters
    };

    [Fact]
    public void RefusedUris_HasCases() => RefusedUris.Count.Should().BeGreaterThan(0);

    [Theory]
    [MemberData(nameof(RefusedUris))]
    public void Validate_CreateAndUpdateWithARefusedUri_FailWithTheCode(string uri)
    {
        var create = new CreateApplicationCommandValidator().Validate(
            new CreateApplicationCommand("MCP", "MCP", ResourceUri: uri));
        var update = new UpdateApplicationCommandValidator().Validate(
            new UpdateApplicationCommand(Guid.NewGuid(), "MCP", ResourceUri: uri));

        foreach (var result in new[] { create, update })
        {
            var failure = Assert.Single(result.Errors);
            failure.ErrorCode.Should().Be(ApplicationErrors.ResourceUriInvalid.Code);
            failure.PropertyName.Should().Be(nameof(CreateApplicationCommand.ResourceUri));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_NoUri_IsValid(string? uri)
    {
        new CreateApplicationCommandValidator().Validate(
            new CreateApplicationCommand("MCP", "MCP", ResourceUri: uri)).IsValid.Should().BeTrue();
        new UpdateApplicationCommandValidator().Validate(
            new UpdateApplicationCommand(Guid.NewGuid(), "MCP", ResourceUri: uri)).IsValid.Should().BeTrue();
    }

    [Fact]
    public void TheCodes_ArePublished_TheFormatOnTheField_TheConflictOnNone()
    {
        var invalid = PublishedErrorCodes.All[ApplicationErrors.ResourceUriInvalid.Code];
        invalid.Status.Should().Be(400);
        invalid.Source.Should().Be("catalog");
        invalid.Pointer.Should().Be("#/resourceUri");

        var inUse = PublishedErrorCodes.All[ApplicationErrors.ResourceUriInUse.Code];
        inUse.Status.Should().Be(409);
        inUse.Source.Should().Be("catalog");
        ApplicationErrors.ResourceUriInUse.Type.Should().Be(ErrorType.Conflict);
    }

    // --- the entity ---

    [Theory]
    [InlineData("  https://mcp.example.test/mcp ", Resource)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void SetResourceUri_TrimsIt_AndBlankClearsIt(string? submitted, string? stored)
    {
        var application = TestHelpers.CreateApplication(code: "MCP");
        application.LoadResourceUri("https://old.example.test/mcp");

        application.SetResourceUri(submitted, Guid.NewGuid());

        application.ResourceUri.Should().Be(stored);
    }

    [Theory]
    [InlineData(Resource, false, true)]
    [InlineData(null, false, false)]                           // absent: authorize requires it
    [InlineData("https://evil.example.test/mcp", false, false)] // another server's address
    [InlineData(Resource + "/", false, false)]                  // a trailing slash is another address
    [InlineData("https://MCP.example.test/mcp", false, false)]  // so is another letter case
    [InlineData(Resource, true, false)]                         // repeated, even when the first matches
    public void AdmitsAuthorizeResource_WithAnAddress_AdmitsExactlyThatAddressOnce(string? resource, bool repeated, bool admitted)
    {
        var application = TestHelpers.CreateApplication(code: "MCP");
        application.LoadResourceUri(Resource);

        application.AdmitsAuthorizeResource(resource, repeated).Should().Be(admitted);
    }

    [Theory]
    [InlineData(Resource, false, true)]
    [InlineData(null, false, true)]                             // absent: the token is already bound (D1)
    [InlineData("https://evil.example.test/mcp", false, false)]
    [InlineData(Resource + "/", false, false)]
    [InlineData(Resource, true, false)]
    public void AdmitsTokenResource_WithAnAddress_AdmitsThatAddressOrNone(string? resource, bool repeated, bool admitted)
    {
        var application = TestHelpers.CreateApplication(code: "MCP");
        application.LoadResourceUri(Resource);

        application.AdmitsTokenResource(resource, repeated).Should().Be(admitted);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("https://anything.example.test/", false)]
    [InlineData("not even an address", true)]
    public void WithoutAnAddress_BothRules_IgnoreTheParameter(string? resource, bool repeated)
    {
        var application = TestHelpers.CreateApplication(code: "CRM");

        application.AdmitsAuthorizeResource(resource, repeated).Should().BeTrue();
        application.AdmitsTokenResource(resource, repeated).Should().BeTrue();
    }

    // --- the handlers ---

    [Fact]
    public async Task Handle_CreateWithAUri_RegistersIt_AndAuditsItAsAChangeFromNone()
    {
        var (result, persisted, publisher, repository) = await CreateWith($" {Resource} ", inUse: false);

        result.Value.ResourceUri.Should().Be(Resource);
        persisted!.ResourceUri.Should().Be(Resource);
        repository.Verify(r => r.IsResourceUriInUseAsync(Resource, null, It.IsAny<CancellationToken>()), Times.Once);
        publisher.Verify(p => p.Publish(
            It.Is<ApplicationRedirectUrisChangedEvent>(e =>
                e.ResourceUri != null && e.ResourceUri.Before == null && e.ResourceUri.After == Resource),
            CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task Handle_CreateWithAnAddressInUse_ReturnsTheConflict_AndWritesNothing()
    {
        var (result, persisted, publisher, _) = await CreateWith(Resource, inUse: true);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(ApplicationErrors.ResourceUriInUse.Code);
        result.FirstError.Type.Should().Be(ErrorType.Conflict);
        persisted.Should().BeNull();
        publisher.Verify(p => p.Publish(It.IsAny<ApplicationRedirectUrisChangedEvent>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_CreateWithoutAUri_LooksNothingUp()
    {
        var (result, persisted, _, repository) = await CreateWith(null, inUse: true);

        result.IsError.Should().BeFalse();
        persisted!.ResourceUri.Should().BeNull();
        repository.Verify(r => r.IsResourceUriInUseAsync(It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_UpdateWithAUri_ReplacesIt_AndAuditsBeforeAndAfter()
    {
        var (result, saved, publisher, repository) = await UpdateWith("https://mcp.example.test/v2");

        result.Value.ResourceUri.Should().Be("https://mcp.example.test/v2");
        saved.ResourceUri.Should().Be("https://mcp.example.test/v2");
        repository.Verify(r => r.IsResourceUriInUseAsync("https://mcp.example.test/v2", saved.Id, It.IsAny<CancellationToken>()), Times.Once);
        repository.Verify(r => r.UpdateAsync(saved, It.IsAny<CancellationToken>()), Times.Once);
        publisher.Verify(p => p.Publish(
            It.Is<ApplicationRedirectUrisChangedEvent>(e =>
                e.ResourceUri != null &&
                e.ResourceUri.Before == Resource &&
                e.ResourceUri.After == "https://mcp.example.test/v2"),
            CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task Handle_UpdateWithAnAddressInUse_ReturnsTheConflict_AndWritesNothing()
    {
        var (result, _, publisher, repository) = await UpdateWith("https://mcp.example.test/v2", inUse: true);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(ApplicationErrors.ResourceUriInUse.Code);
        repository.Verify(r => r.UpdateAsync(It.IsAny<ApplicationEntity>(), It.IsAny<CancellationToken>()), Times.Never);
        publisher.Verify(p => p.Publish(It.IsAny<ApplicationRedirectUrisChangedEvent>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_UpdateWithItsOwnAddress_LooksNothingUp_AndAuditsNothing()
    {
        var (result, saved, publisher, repository) = await UpdateWith(Resource, inUse: true);

        result.IsError.Should().BeFalse("an unchanged address is the application's own");
        saved.ResourceUri.Should().Be(Resource);
        repository.Verify(r => r.IsResourceUriInUseAsync(It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
        publisher.Verify(p => p.Publish(It.IsAny<ApplicationRedirectUrisChangedEvent>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_UpdateWithoutTheField_LeavesItAsItIs_AndAuditsNothing()
    {
        var (result, saved, publisher, _) = await UpdateWith(null);

        result.Value.ResourceUri.Should().Be(Resource);
        saved.ResourceUri.Should().Be(Resource);
        publisher.Verify(p => p.Publish(It.IsAny<ApplicationRedirectUrisChangedEvent>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_UpdateWithTheEmptyString_ClearsIt_AndAuditsTheRemoval()
    {
        var (result, saved, publisher, repository) = await UpdateWith("");

        result.Value.ResourceUri.Should().BeNull();
        saved.ResourceUri.Should().BeNull("an empty address means the resource parameter is ignored again");
        repository.Verify(r => r.IsResourceUriInUseAsync(It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
        publisher.Verify(p => p.Publish(
            It.Is<ApplicationRedirectUrisChangedEvent>(e =>
                e.ResourceUri != null && e.ResourceUri.Before == Resource && e.ResourceUri.After == null),
            CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task Handle_Get_ReturnsIt()
    {
        var id = Guid.NewGuid();
        var application = TestHelpers.CreateApplication(id: id, code: "MCP");
        application.LoadResourceUri(Resource);
        var repository = new Mock<IApplicationRepository>();
        repository.Setup(r => r.GetByIdAsync(id, It.IsAny<CancellationToken>())).ReturnsAsync(application);

        var result = await new GetApplicationByIdQueryHandler(
                repository.Object,
                new Mock<IUserRepository>().Object,
                ApplicationTestImages.Composer(),
                new Mock<ILogger<GetApplicationByIdQueryHandler>>().Object)
            .Handle(new GetApplicationByIdQuery(id), CancellationToken.None);

        result.Value.ResourceUri.Should().Be(Resource);
    }

    private static async Task<(ErrorOr<ApplicationDto> Result, ApplicationEntity? Persisted, Mock<MediatR.IPublisher> Publisher, Mock<IApplicationRepository> Repository)> CreateWith(
        string? submitted, bool inUse)
    {
        var repository = new Mock<IApplicationRepository>();
        repository.Setup(r => r.ExistsByCodeAsync("MCP", It.IsAny<CancellationToken>())).ReturnsAsync(false);
        repository
            .Setup(r => r.IsResourceUriInUseAsync(It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(inUse);
        ApplicationEntity? persisted = null;
        repository
            .Setup(r => r.CreateAsync(It.IsAny<ApplicationEntity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ApplicationEntity app, CancellationToken _) => persisted = app);
        var publisher = new Mock<MediatR.IPublisher>();

        var result = await new CreateApplicationCommandHandler(
                repository.Object,
                ApplicationTestImages.Composer(),
                ApplicationTestImages.Guard(new Mock<IUploadedImageRepository>()),
                publisher.Object,
                new Auth.Infrastructure.MediatRDomainEventDispatcher(Mock.Of<MediatR.IPublisher>()),
                new Mock<ILogger<CreateApplicationCommandHandler>>().Object)
            .Handle(new CreateApplicationCommand("MCP", "MCP", ResourceUri: submitted) { CreatedBy = Guid.NewGuid() },
                CancellationToken.None);

        return (result, persisted, publisher, repository);
    }

    private static async Task<(ErrorOr<ApplicationDto> Result, ApplicationEntity Saved, Mock<MediatR.IPublisher> Publisher, Mock<IApplicationRepository> Repository)> UpdateWith(
        string? submitted, bool inUse = false)
    {
        var id = Guid.NewGuid();
        var application = TestHelpers.CreateApplication(id: id, code: "MCP", name: "MCP");
        application.LoadResourceUri(Resource);

        var repository = new Mock<IApplicationRepository>();
        repository.Setup(r => r.GetByIdAsync(id, It.IsAny<CancellationToken>())).ReturnsAsync(application);
        repository
            .Setup(r => r.IsResourceUriInUseAsync(It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(inUse);
        var permissions = new Mock<IPermissionRepository>();
        var publisher = new Mock<MediatR.IPublisher>();

        var handler = new UpdateApplicationCommandHandler(
            repository.Object,
            new Mock<ICredentialRevocationService>().Object,
            Mock.Of<IAuthorizationCodeRepository>(),
            ApplicationTestImages.Composer(),
            new Auth.Application.Common.ApplicationRoleUsabilityCheck(new Mock<IRoleRepository>().Object, permissions.Object),
            new Auth.Application.Common.PermissionGrantGuard(permissions.Object),
            ApplicationTestImages.Guard(new Mock<IUploadedImageRepository>()),
            publisher.Object,
            new Auth.Infrastructure.MediatRDomainEventDispatcher(Mock.Of<MediatR.IPublisher>()),
            new Mock<ILogger<UpdateApplicationCommandHandler>>().Object);

        var result = await handler.Handle(
            new UpdateApplicationCommand(id, "MCP", ResourceUri: submitted) { ModifiedBy = Guid.NewGuid() },
            CancellationToken.None);

        return (result, application, publisher, repository);
    }
}
