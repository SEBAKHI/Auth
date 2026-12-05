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
/// OI-155 PR B2, TB2-8: an application's back-channel logout address, where this server posts its
/// logout tokens. Create, update and get carry it; null on update leaves it (an older client
/// cannot strip it), the empty string clears it; a change is audited with what it held before and
/// after, in the redirect allowlists' row (where the server sends tokens is the same question).
/// </summary>
public class BackchannelLogoutUriTests
{
    private const string Receiver = "https://crm.example.com/bff/backchannel-logout";

    public static TheoryData<string> AcceptedUris => new()
    {
        Receiver,
        "https://crm.example.com/backchannel-logout?tenant=a",
        "https://10.0.0.5:8443/backchannel-logout",     // a private network: allowed on purpose
        "http://localhost:5173/backchannel-logout",
        "http://127.0.0.1:8080/backchannel-logout",
        "http://[::1]:8080/backchannel-logout",
        "  https://crm.example.com/logout  ",          // padded input is trimmed
        "https://crm.example.com/" + new string('a', 476), // exactly 500 characters
    };

    [Fact]
    public void AcceptedUris_HasCases() => AcceptedUris.Count.Should().BeGreaterThan(0);

    [Theory]
    [MemberData(nameof(AcceptedUris))]
    public void Validate_CreateAndUpdateWithAnAcceptedUri_AreValid(string uri)
    {
        new CreateApplicationCommandValidator().Validate(
            new CreateApplicationCommand("CRM", "CRM", BackchannelLogoutUri: uri)).IsValid.Should().BeTrue();
        new UpdateApplicationCommandValidator().Validate(
            new UpdateApplicationCommand(Guid.NewGuid(), "CRM", BackchannelLogoutUri: uri)).IsValid.Should().BeTrue();
    }

    public static TheoryData<string> RefusedUris => new()
    {
        "http://crm.example.com/backchannel-logout",    // http off loopback
        "http://127.0.0.2/backchannel-logout",          // not one of the three development hosts
        "/backchannel-logout",                          // relative
        "crm.example.com/backchannel-logout",           // no scheme
        Receiver + "#logout",                           // fragment
        Receiver + "#",                                 // an empty fragment is still one
        "https://user:secret@crm.example.com/logout",   // user information
        "https://crm.example.com@evil.example.com/logout", // user information posing as the host
        "https://crm.example.com/logouté",          // not printable ASCII
        "https://crm.example.com/log out",              // a space is not printable here
        "javascript:alert(1)",
        "ftp://crm.example.com/logout",
        "https://crm.example.com/" + new string('a', 477), // 501 characters
    };

    [Fact]
    public void RefusedUris_HasCases() => RefusedUris.Count.Should().BeGreaterThan(0);

    [Theory]
    [MemberData(nameof(RefusedUris))]
    public void Validate_CreateAndUpdateWithARefusedUri_FailWithTheCode(string uri)
    {
        var create = new CreateApplicationCommandValidator().Validate(
            new CreateApplicationCommand("CRM", "CRM", BackchannelLogoutUri: uri));
        var update = new UpdateApplicationCommandValidator().Validate(
            new UpdateApplicationCommand(Guid.NewGuid(), "CRM", BackchannelLogoutUri: uri));

        foreach (var result in new[] { create, update })
        {
            var failure = Assert.Single(result.Errors);
            failure.ErrorCode.Should().Be(ApplicationErrors.BackchannelLogoutUriInvalid.Code);
            failure.PropertyName.Should().Be(nameof(CreateApplicationCommand.BackchannelLogoutUri));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_NoUri_IsValid(string? uri)
    {
        new CreateApplicationCommandValidator().Validate(
            new CreateApplicationCommand("CRM", "CRM", BackchannelLogoutUri: uri)).IsValid.Should().BeTrue();
        new UpdateApplicationCommandValidator().Validate(
            new UpdateApplicationCommand(Guid.NewGuid(), "CRM", BackchannelLogoutUri: uri)).IsValid.Should().BeTrue();
    }

    [Fact]
    public void TheCode_IsPublishedAs400WithThePointerToTheField()
    {
        var published = PublishedErrorCodes.All[ApplicationErrors.BackchannelLogoutUriInvalid.Code];

        published.Status.Should().Be(400);
        published.Source.Should().Be("catalog");
        published.Pointer.Should().Be("#/backchannelLogoutUri");
    }

    // --- the handlers ---

    [Fact]
    public async Task Handle_CreateWithAUri_RegistersIt_AndAuditsItAsAChangeFromNone()
    {
        var repository = new Mock<IApplicationRepository>();
        repository.Setup(r => r.ExistsByCodeAsync("CRM", It.IsAny<CancellationToken>())).ReturnsAsync(false);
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
            .Handle(new CreateApplicationCommand("CRM", "CRM", BackchannelLogoutUri: $" {Receiver} ") { CreatedBy = Guid.NewGuid() },
                CancellationToken.None);

        result.Value.BackchannelLogoutUri.Should().Be(Receiver);
        persisted!.BackchannelLogoutUri.Should().Be(Receiver);
        publisher.Verify(p => p.Publish(
            It.Is<ApplicationRedirectUrisChangedEvent>(e =>
                e.BackchannelLogoutUri != null && e.BackchannelLogoutUri.Before == null && e.BackchannelLogoutUri.After == Receiver),
            CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task Handle_UpdateWithAUri_ReplacesIt_AndAuditsBeforeAndAfter()
    {
        var (result, saved, publisher) = await UpdateWith("https://crm.example.com/logout");

        result.Value.BackchannelLogoutUri.Should().Be("https://crm.example.com/logout");
        saved.BackchannelLogoutUri.Should().Be("https://crm.example.com/logout");
        publisher.Verify(p => p.Publish(
            It.Is<ApplicationRedirectUrisChangedEvent>(e =>
                e.BackchannelLogoutUri != null &&
                e.BackchannelLogoutUri.Before == Receiver &&
                e.BackchannelLogoutUri.After == "https://crm.example.com/logout"),
            CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task Handle_UpdateWithoutTheField_LeavesItAsItIs_AndAuditsNothing()
    {
        var (result, saved, publisher) = await UpdateWith(null);

        result.Value.BackchannelLogoutUri.Should().Be(Receiver);
        saved.BackchannelLogoutUri.Should().Be(Receiver);
        publisher.Verify(p => p.Publish(It.IsAny<ApplicationRedirectUrisChangedEvent>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_UpdateWithTheEmptyString_ClearsIt()
    {
        var (result, saved, _) = await UpdateWith("");

        result.Value.BackchannelLogoutUri.Should().BeNull();
        saved.BackchannelLogoutUri.Should().BeNull("an empty address means the application is not told");
    }

    [Fact]
    public async Task Handle_Get_ReturnsIt()
    {
        var id = Guid.NewGuid();
        var application = TestHelpers.CreateApplication(id: id, code: "CRM");
        application.LoadBackchannelLogoutUri(Receiver);
        var repository = new Mock<IApplicationRepository>();
        repository.Setup(r => r.GetByIdAsync(id, It.IsAny<CancellationToken>())).ReturnsAsync(application);

        var result = await new GetApplicationByIdQueryHandler(
                repository.Object,
                new Mock<IUserRepository>().Object,
                ApplicationTestImages.Composer(),
                new Mock<ILogger<GetApplicationByIdQueryHandler>>().Object)
            .Handle(new GetApplicationByIdQuery(id), CancellationToken.None);

        result.Value.BackchannelLogoutUri.Should().Be(Receiver);
    }

    private static async Task<(ErrorOr<ApplicationDto> Result, ApplicationEntity Saved, Mock<MediatR.IPublisher> Publisher)> UpdateWith(
        string? submitted)
    {
        var id = Guid.NewGuid();
        var application = TestHelpers.CreateApplication(id: id, code: "CRM", name: "CRM");
        application.LoadBackchannelLogoutUri(Receiver);

        var repository = new Mock<IApplicationRepository>();
        repository.Setup(r => r.GetByIdAsync(id, It.IsAny<CancellationToken>())).ReturnsAsync(application);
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
            new UpdateApplicationCommand(id, "CRM", BackchannelLogoutUri: submitted) { ModifiedBy = Guid.NewGuid() },
            CancellationToken.None);

        result.IsError.Should().BeFalse();
        repository.Verify(r => r.UpdateAsync(application, It.IsAny<CancellationToken>()), Times.Once);
        return (result, application, publisher);
    }
}
