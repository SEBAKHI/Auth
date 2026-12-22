using Auth.Application.Features.Secrets.Common;
using Auth.Application.Features.Users.AssignRole;
using Auth.Application.Features.Users.Common;
using Auth.Application.Features.Users.CreateUsers;
using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Infrastructure;
using Auth_API.Modules.AuditLog.EventHandlers;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using AuditLogEntity = Auth.Domain.Entities.AuditLog;

namespace Auth_API.Tests.StartedActs;

/// <summary>
/// OI-341 T3: an event handler that fails, through MediatR's own container with the publisher Program.cs registers.
/// The act that published succeeds, the handlers after it run, and one Error line names the handler and the event.
/// </summary>
/// <remarks>
/// Deliberate breaks, verified red: MediatR's default publisher in its place; the whole event written in the line.
/// </remarks>
public sealed class IsolatingNotificationPublisherTests
{
    private readonly CapturingLogger<IsolatingNotificationPublisher> _log = new();

    private sealed class Failing<TEvent>(Exception failure) : INotificationHandler<TEvent> where TEvent : INotification
    {
        public Task Handle(TEvent notification, CancellationToken cancellationToken) => Task.FromException(failure);
    }

    private sealed class Counting<TEvent> : INotificationHandler<TEvent> where TEvent : INotification
    {
        public List<TEvent> Seen { get; } = [];

        public Task Handle(TEvent notification, CancellationToken cancellationToken)
        {
            Seen.Add(notification);
            return Task.CompletedTask;
        }
    }

    /// <summary>MediatR over the application's assembly, which declares no event handler, and the handlers given.</summary>
    private IPublisher Publisher(Action<IServiceCollection> handlers)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ILogger<IsolatingNotificationPublisher>>(_log);
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssemblyContaining<IPasswordHasher>();
            cfg.NotificationPublisherType = typeof(IsolatingNotificationPublisher);
        });
        handlers(services);
        return services.BuildServiceProvider().GetRequiredService<IPublisher>();
    }

    private static UserCreatedEvent Created() => new(Guid.NewGuid(), "rana@example.com", "Rana", "Haddad", Guid.NewGuid());

    [Fact]
    public async Task AHandlerThatThrows_FailsNothing_AndTheHandlersAfterItRun()
    {
        var after = new Counting<UserCreatedEvent>();
        var failure = new TimeoutException("the audit store did not answer");
        var publisher = Publisher(services => services
            .AddSingleton<INotificationHandler<UserCreatedEvent>>(new Failing<UserCreatedEvent>(failure))
            .AddSingleton<INotificationHandler<UserCreatedEvent>>(after));
        var created = Created();

        await publisher.Publish(created, CancellationToken.None);

        after.Seen.Should().Equal(created);
        var line = _log.Entries.Should().ContainSingle().Subject;
        line.Level.Should().Be(LogLevel.Error);
        line.Exception.Should().BeSameAs(failure);
        line.Message.Should().Contain("Failing").And.Contain(nameof(UserCreatedEvent));
        foreach (var value in new[] { created.UserId.ToString(), created.Email, created.FirstName, created.LastName, created.CreatedBy.ToString() })
        {
            line.Message.Should().NotContain(value, "an event may carry an address, a link or a code");
            line.Values.Should().NotContain(written => written.Contains(value));
        }
    }

    /// <summary>A handler's own deadline is its failure: the publish was not asked to stop.</summary>
    [Fact]
    public async Task ACancellationNobodyAskedFor_IsAFailureLikeAnyOther()
    {
        var after = new Counting<UserCreatedEvent>();
        var publisher = Publisher(services => services
            .AddSingleton<INotificationHandler<UserCreatedEvent>>(new Failing<UserCreatedEvent>(new TaskCanceledException()))
            .AddSingleton<INotificationHandler<UserCreatedEvent>>(after));

        await publisher.Publish(Created(), CancellationToken.None);

        after.Seen.Should().ContainSingle();
        _log.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Error);
    }

    [Fact]
    public async Task ACancellationThePublisherAskedFor_IsPassedOn()
    {
        using var asked = new CancellationTokenSource();
        await asked.CancelAsync();
        var after = new Counting<UserCreatedEvent>();
        var publisher = Publisher(services => services
            .AddSingleton<INotificationHandler<UserCreatedEvent>>(new Failing<UserCreatedEvent>(new OperationCanceledException()))
            .AddSingleton<INotificationHandler<UserCreatedEvent>>(after));

        await publisher.Invoking(p => p.Publish(Created(), asked.Token)).Should().ThrowAsync<OperationCanceledException>();

        after.Seen.Should().BeEmpty();
        _log.Entries.Should().BeEmpty();
    }

    /// <summary>
    /// A batch with an audit log that answers nothing: each account arrives with its role, the batch goes
    /// on to the next person, and the later handler of the same event runs.
    /// </summary>
    [Fact]
    public async Task ABatch_WhoseAuditRowsCannotBeWritten_StillAddsEverybodyWithTheirRole()
    {
        var log = new Mock<IAuditLogRepository>();
        log.Setup(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
        var after = new Counting<UserCreatedEvent>();
        var welcomed = new Counting<WelcomeMessageRequestedEvent>();
        var publisher = Publisher(services => services
            .AddSingleton<INotificationHandler<UserCreatedEvent>>(
                new UserCreatedAuditEventHandler(log.Object, NullLogger<UserCreatedAuditEventHandler>.Instance))
            .AddSingleton<INotificationHandler<UserCreatedEvent>>(after)
            .AddSingleton<INotificationHandler<WelcomeMessageRequestedEvent>>(welcomed));
        var users = new Mock<IUserRepository>();
        users.Setup(r => r.TryCreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var role = TestHelpers.CreateRole(applicationId: Guid.NewGuid());
        var roles = new Mock<IRoleRepository>();
        roles.Setup(r => r.GetByIdAsync(role.Id, It.IsAny<CancellationToken>())).ReturnsAsync(role);
        var permissions = new Mock<IPermissionRepository>();
        permissions.Setup(r => r.GetRolePermissionsAsync(role.Id, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var given = new List<Guid>();
        var sender = new Mock<ISender>();
        sender.Setup(s => s.Send(It.IsAny<AssignRoleCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<Success>>, CancellationToken>((command, _) => given.Add(((AssignRoleCommand)command).UserId))
            .ReturnsAsync((ErrorOr<Success>)Result.Success);
        var writer = new NewAccountWriter(users.Object, TestHelpers.CreatePassingReservationGuard(), Mock.Of<IPendingRegistrationConsumer>(),
            new MediatRDomainEventDispatcher(publisher), NullLogger<NewAccountWriter>.Instance);
        sender.Setup(s => s.Send(It.IsAny<Auth.Application.Features.Users.CreatePasswordlessUser.CreatePasswordlessUserCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<Guid>> command, CancellationToken token) =>
                new Auth.Application.Features.Users.CreatePasswordlessUser.CreatePasswordlessUserCommandHandler(writer)
                    .Handle((Auth.Application.Features.Users.CreatePasswordlessUser.CreatePasswordlessUserCommand)command, token));
        var creation = new BulkAccountCreation(roles.Object, permissions.Object, new PlatformGrantProof(GrantProofs.Guard(true).Object),
            TestHelpers.CreatePlatformMfaPolicy(enforce: false), sender.Object, publisher,
            TestHelpers.CreateOptions(new EmailSettings { Enabled = true }));
        NewAccount Person(string email) => new(email, "Rana", "Haddad", null, null, "ar", null, AccountType.Team, role.Id);

        var result = await new CreateUsersWithWelcomeCommandHandler(creation, sender.Object).Handle(
            new CreateUsersWithWelcomeCommand([Person("a@example.com"), Person("b@example.com")]) { CreatedBy = Guid.NewGuid() },
            CancellationToken.None);

        result.Value.Created.Should().HaveCount(2).And.OnlyContain(account => account.RoleError == null);
        given.Should().Equal(result.Value.Created.Select(account => account.UserId));
        welcomed.Seen.Select(welcome => welcome.UserId).Should().Equal(given);
        after.Seen.Should().HaveCount(2);
        _log.Entries.Should().HaveCount(2).And.OnlyContain(line =>
            line.Level == LogLevel.Error && line.Message.Contains(nameof(UserCreatedAuditEventHandler)));
    }

    /// <summary>
    /// A secret's write says who changed which key even when no row can be written: the handler's own line, since its
    /// failure no longer reaches the write that published it.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the handler's catch dropped, which leaves the publisher's line alone.</remarks>
    [Fact]
    public async Task ASecretWrite_WhoseRowCannotBeWritten_LeavesALineThatNamesTheKeyAndTheAdministrator()
    {
        var log = new Mock<IAuditLogRepository>();
        log.Setup(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
        var value = new CapturingLogger<SecretValueChangedEventHandler>();
        var operation = new CapturingLogger<SecretOperationExecutedAuditEventHandler>();
        var write = new CapturingLogger<IsolatingNotificationPublisherTests>();
        var publisher = Publisher(services => services
            .AddSingleton<INotificationHandler<SecretValueChangedEvent>>(new SecretValueChangedEventHandler(log.Object, value))
            .AddSingleton<INotificationHandler<SecretOperationExecutedEvent>>(new SecretOperationExecutedAuditEventHandler(log.Object, operation)));
        var administrator = Guid.NewGuid();

        await publisher.PublishSecretWriteAuditAsync(new SecretValueChangedEvent("Email.Password", administrator), write, "Email.Password", administrator);
        var challenge = Guid.NewGuid();
        await publisher.PublishSecretWriteAuditAsync(
            new SecretOperationExecutedEvent(challenge, SecretOperation.GenerateRsaKey, administrator, KeyringAction.Stage, KeyId: "key-2"),
            write, "The signing key", administrator);

        value.Entries.Should().ContainSingle(line => line.Level == LogLevel.Error)
            .Which.Message.Should().Contain("Email.Password").And.Contain(administrator.ToString());
        operation.Entries.Should().ContainSingle(line => line.Level == LogLevel.Error)
            .Which.Message.Should().ContainAll("GenerateRsaKey", "Stage", "key-2", challenge.ToString(), administrator.ToString());
        _log.Entries.Should().BeEmpty("each failure leaves one line");
        write.Entries.Should().BeEmpty("each failure leaves one line");
    }

    /// <remarks>Deliberate break, verified red: the line taken out of Program.cs.</remarks>
    [Fact]
    public void TheApi_PublishesThroughIt()
    {
        var program = ApiSourceScan.ProductionSources()
            .Single(source => source.File.EndsWith(Path.Combine("Auth_API", "Program.cs"), StringComparison.Ordinal)).Source;
        var registration = program[program.IndexOf("builder.Services.AddMediatR(cfg =>", StringComparison.Ordinal)..];
        registration = registration[..registration.IndexOf("});", StringComparison.Ordinal)];

        registration.Should().MatchRegex(@"(?m)^\s*cfg\.NotificationPublisherType = typeof\(Auth\.Infrastructure\.IsolatingNotificationPublisher\);");
        registration.Should().NotContain("cfg.NotificationPublisher =", "the type decides alone");
    }
}
