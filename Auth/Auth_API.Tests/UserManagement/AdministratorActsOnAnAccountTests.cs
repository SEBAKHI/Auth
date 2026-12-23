using System.Text.Json;
using System.Text.RegularExpressions;
using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.Features.Organizations.DeleteOrganization;
using Auth.Application.Features.Organizations.GrantPermission;
using Auth.Application.Features.Organizations.UpdateMemberRole;
using Auth.Application.Features.Users.ActivateAccount;
using Auth.Application.Features.Users.Common;
using Auth.Application.Features.Users.DeactivateAccount;
using Auth.Application.Features.Users.DeleteUser;
using Auth.Application.Features.Users.LockAccount;
using Auth.Application.Features.Users.RemoveProfileImage;
using Auth.Application.Features.Users.SetProfileImage;
using Auth.Application.Features.Users.UpdateUser;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Primitives;
using Auth_API.Modules.AuditLog.EventHandlers;
using Auth_API.Modules.UserManagement.EventHandlers;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AuditLogEntity = Auth.Domain.Entities.AuditLog;

namespace Auth_API.Tests.UserManagement;

/// <summary>
/// Whatever an administrator does to somebody else's account is recorded, and the person is told
/// (owner decision, 2026-12-21).
/// </summary>
public class AdministratorActsOnAnAccountTests
{
    private static readonly Guid Administrator = Guid.NewGuid();
    private static readonly Guid Person = Guid.NewGuid();
    private static readonly Guid Application = Guid.NewGuid();
    private static readonly Guid Permission = Guid.NewGuid();
    private static readonly DateTime LockEnds = new(2026, 12, 22, 18, 5, 0, DateTimeKind.Utc);
    private static readonly ProfileFieldChange[] Details =
    [
        new(ProfileFields.LastName, "Doe", "حداد"), new(ProfileFields.PhoneNumber, null, "••••233"),
    ];

    // ── No act is left out ───────────────────────────────────────────────────

    /// <summary>What each action of the account rules announces, and whether the person is told by this notice.</summary>
    private static readonly Dictionary<AccountAction, (Type Event, bool Told)> Announces = new()
    {
        [AccountAction.Update] = (typeof(UserProfileUpdatedEvent), true),
        [AccountAction.ProfileImage] = (typeof(UserProfileImageChangedEvent), true),
        // It moves the account between two lists of the console and changes nothing the person has.
        [AccountAction.LeaveTeam] = (typeof(AccountTypeChangedEvent), false),
        [AccountAction.Delete] = (typeof(UserDeletedEvent), true),
        // Its own notice, account-deleted-by-admin: the account is gone when it is sent.
        [AccountAction.PermanentDelete] = (typeof(UserHardDeletedEvent), false),
        [AccountAction.RemoveRole] = (typeof(UserRoleRemovedEvent), true),
        [AccountAction.RevokePermission] = (typeof(UserPermissionRevokedEvent), true),
        [AccountAction.Lock] = (typeof(UserLockedEvent), true),
        [AccountAction.Unlock] = (typeof(UserUnlockedEvent), true),
        [AccountAction.Activate] = (typeof(UserActivatedEvent), true),
        [AccountAction.Deactivate] = (typeof(UserDeactivatedEvent), true),
        // The person's own act, with a notice of its own.
        [AccountAction.RequestOwnDeletion] = (typeof(AccountDeletionRequestedEvent), false),
        // Its own notice too: the two-factor one.
        [AccountAction.ResetTwoFactor] = (typeof(TwoFactorResetEvent), false),
    };

    [Fact]
    public void EveryActionOnAnAccount_IsRecorded_AndSaysWhetherThePersonIsTold()
    {
        Announces.Keys.Should().BeEquivalentTo(Enum.GetValues<AccountAction>(), "a new action has to say what it announces");

        var handlers = typeof(UserLockedAuditEventHandler).Assembly.GetTypes();
        foreach (var (action, (announced, told)) in Announces)
        {
            var handler = typeof(INotificationHandler<>).MakeGenericType(announced);
            handlers.Should().Contain(type => handler.IsAssignableFrom(type) && type.Name.EndsWith("AuditEventHandler", StringComparison.Ordinal),
                $"{action} leaves an audit row");
            handler.IsAssignableFrom(typeof(AccountChangedByAdministratorNotificationEventHandler)).Should().Be(told, $"{action}");
        }

        // What is given is told as well: the grants have rules of their own, not an action.
        typeof(AccountChangedByAdministratorNotificationEventHandler).Should()
            .Implement<INotificationHandler<RoleAssignedEvent>>().And.Implement<INotificationHandler<UserPermissionGrantedEvent>>();
    }

    // ── What the account says changed ────────────────────────────────────────

    /// <remarks>Deliberate breaks, verified red: the whole number kept; every field reported.</remarks>
    [Fact]
    public void AnUpdate_NamesTheFieldsThatChanged_AndKeepsThePhoneNumberOut()
    {
        var user = TestHelpers.CreateUser(id: Person);
        var (first, last) = (user.FirstName, user.LastName);

        var changes = user.UpdateProfile(first, "Hopper", "+905551112233", user.PreferredLanguage, user.TimeZone, user.Theme, Administrator);

        changes.Should().BeEquivalentTo(
        [
            new ProfileFieldChange("lastName", last, "Hopper"),
            new ProfileFieldChange("phoneNumber", null, "••••233"),
        ]);
        user.UpdateProfile(first, "Hopper", "+905551112233", user.PreferredLanguage, user.TimeZone, user.Theme, Administrator)
            .Should().BeEmpty("saving the same values changes nothing");
    }

    [Theory]
    [InlineData(UserStatus.Inactive, true, false)]
    [InlineData(UserStatus.Locked, true, true)]
    [InlineData(UserStatus.Active, false, true)]
    public void AStatus_IsAnnounced_OnlyWhenItIsNotWhatItWas(UserStatus from, bool activated, bool deactivated)
    {
        var (first, second) = (TestHelpers.CreateUser(status: from), TestHelpers.CreateUser(status: from));

        first.Activate(Administrator);
        second.Deactivate(Administrator);

        first.DomainEvents.OfType<UserActivatedEvent>().Should().HaveCount(activated ? 1 : 0);
        second.DomainEvents.OfType<UserDeactivatedEvent>().Should().HaveCount(deactivated ? 1 : 0);
    }

    // ── The handlers that used to act in silence ─────────────────────────────

    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IRoleRepository> _roles = new();
    private readonly Mock<IPermissionRepository> _permissions = new();
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IOrganizationRepository> _organizations = new();
    private readonly Mock<IPublisher> _publisher = new();
    private readonly List<object> _announced = [];

    public AdministratorActsOnAnAccountTests()
    {
        _publisher.Setup(p => p.Publish(It.IsAny<INotification>(), It.IsAny<CancellationToken>()))
            .Callback((INotification announced, CancellationToken token) =>
            {
                token.CanBeCanceled.Should().BeFalse("the change is saved, whatever the caller does now");
                _announced.Add(announced);
            });
        _roles.Setup(r => r.GetUserRolesAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _permissions.Setup(p => p.GetUserEffectivePermissionsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
    }

    private User Account(bool confirmed = true)
    {
        var user = TestHelpers.CreateUser(id: Person, emailConfirmed: confirmed, preferredLanguage: "ar");
        _users.Setup(r => r.GetByIdAsync(Person, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        _users.Setup(r => r.GetByIdIncludeDeletedAsync(Person, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        return user;
    }

    private Task<ErrorOr<Auth.Application.DTOs.UserDto>> UpdateAsync(UpdateUserCommand command) =>
        new UpdateUserCommandHandler(
                _users.Object, _roles.Object, _permissions.Object, AccountRules.Policy(_permissions), _publisher.Object, Mock.Of<ILogger<UpdateUserCommandHandler>>())
            .Handle(command with { ModifiedBy = Administrator }, CancellationToken.None);

    /// <summary>
    /// The language and the time zone take no null in the database, so an update that left one out
    /// answered 500. It keeps the person's own.
    /// </summary>
    /// <remarks>Deliberate breaks, verified red: either one written as it came; the event dropped.</remarks>
    [Fact]
    public async Task AnUpdateThatLeavesTheLanguageOut_KeepsThePersonsOwn_AndIsAnnounced()
    {
        var user = Account();
        var zone = user.TimeZone;

        var result = await UpdateAsync(new UpdateUserCommand(Person, user.FirstName, "Hopper"));

        (result.Value.PreferredLanguage, result.Value.TimeZone).Should().Be(("ar", zone));
        zone.Should().NotBeNull();
        var announced = _announced.Should().ContainSingle().Which.Should().BeOfType<UserProfileUpdatedEvent>().Subject;
        (announced.UserId, announced.UpdatedBy).Should().Be((Person, Administrator));
        announced.Changes.Select(change => change.Field).Should().Equal("lastName");
    }

    [Fact]
    public async Task AnUpdateThatChangesNothing_IsNotAnnounced()
    {
        var user = Account();

        await UpdateAsync(new UpdateUserCommand(Person, user.FirstName, user.LastName, user.PhoneNumber?.Value));

        _announced.Should().BeEmpty();
    }

    /// <remarks>Deliberate break, verified red: the actor not looked at.</remarks>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SomebodyElsesPicture_IsAnnounced_AndOnesOwnIsNot(bool own)
    {
        var user = Account();
        var actor = own ? Person : Administrator;
        var uploads = new Mock<IUploadedImageRepository>();
        uploads.Setup(u => u.TryAttachAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

        await new SetProfileImageCommandHandler(_users.Object, AccountRules.Policy(), Mock.Of<IImageStorageService>(), uploads.Object, _publisher.Object)
            .Handle(new SetProfileImageCommand(user.Id, "images/new.png", actor), CancellationToken.None);
        await new RemoveProfileImageCommandHandler(_users.Object, AccountRules.Policy(), Mock.Of<IImageStorageService>(), _publisher.Object)
            .Handle(new RemoveProfileImageCommand(user.Id, actor), CancellationToken.None);
        // Nothing left to remove: nothing happens.
        await new RemoveProfileImageCommandHandler(_users.Object, AccountRules.Policy(), Mock.Of<IImageStorageService>(), _publisher.Object)
            .Handle(new RemoveProfileImageCommand(user.Id, actor), CancellationToken.None);

        _announced.Should().Equal(own
            ? []
            :
            [
                new UserProfileImageChangedEvent(Person, Removed: false, Administrator),
                new UserProfileImageChangedEvent(Person, Removed: true, Administrator),
            ]);
    }

    /// <remarks>Deliberate breaks, verified red, one each: the dispatch dropped.</remarks>
    [Fact]
    public async Task ActivatingAndDeactivating_AreAnnounced()
    {
        var user = Account();
        _users.SetupAuthorityChange();
        var dispatched = new List<IDomainEvent>();
        var dispatcher = new Mock<IDomainEventDispatcher>();
        dispatcher.Setup(d => d.DispatchEventsAsync(user, CancellationToken.None))
            .Callback((AggregateRoot root, CancellationToken _) => { dispatched.AddRange(root.DomainEvents); root.ClearDomainEvents(); })
            .Returns(Task.CompletedTask);

        await new DeactivateAccountCommandHandler(
                _users.Object, AccountRules.Policy(users: _users), dispatcher.Object, Mock.Of<ICredentialRevocationService>(), Mock.Of<ILogger<DeactivateAccountCommandHandler>>())
            .Handle(new DeactivateAccountCommand(Person, Administrator), CancellationToken.None);
        // Each says its own: one left waiting on the account would go out with the next.
        dispatched.Should().Equal(new UserDeactivatedEvent(Person, Administrator));

        await new ActivateAccountCommandHandler(_users.Object, AccountRules.Policy(), dispatcher.Object, Mock.Of<ILogger<ActivateAccountCommandHandler>>())
            .Handle(new ActivateAccountCommand(Person, Administrator), CancellationToken.None);

        dispatched.Should().Equal(new UserDeactivatedEvent(Person, Administrator), new UserActivatedEvent(Person, Administrator));
    }

    /// <remarks>Deliberate breaks, verified red, one each: the publish dropped.</remarks>
    [Fact]
    public async Task WhatHappensInsideAnOrganization_IsAnnouncedToo()
    {
        var owner = Guid.NewGuid();
        var organization = TestHelpers.CreateOrganization(ownerId: owner);
        var (before, after) = (TestHelpers.CreateRole(code: "org-viewer", name: "Viewer"), TestHelpers.CreateRole(code: "org-member", name: "Member"));
        var permission = TestHelpers.CreatePermission(code: "crm:read", applicationId: Application);
        Account();
        _organizations.Setup(r => r.GetByIdAsync(organization.Id, It.IsAny<CancellationToken>())).ReturnsAsync(organization);
        _organizations.Setup(r => r.GetMembershipAsync(organization.Id, Person, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => OrganizationUser.Create(organization.Id, Person, before.Id, owner));
        _organizations.Setup(r => r.IsApplicationEnabledAsync(organization.Id, Application, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _organizations.Setup(r => r.GetEffectiveGrantsAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _organizations.Setup(r => r.GetByOwnerAsync(owner, It.IsAny<CancellationToken>())).ReturnsAsync([organization]);
        _organizations.Setup(r => r.GetMemberCountsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, int> { [organization.Id] = 1 });
        _roles.Setup(r => r.GetByIdAsync(before.Id, It.IsAny<CancellationToken>())).ReturnsAsync(before);
        _roles.Setup(r => r.GetByIdAsync(after.Id, It.IsAny<CancellationToken>())).ReturnsAsync(after);
        _applications.Setup(r => r.GetByIdAsync(Application, It.IsAny<CancellationToken>())).ReturnsAsync(TestHelpers.CreateApplication(id: Application));
        _permissions.Setup(r => r.GetByIdAsync(permission.Id, It.IsAny<CancellationToken>())).ReturnsAsync(permission);
        _permissions.GrantsFollowCodes();
        _permissions.Setup(p => p.GetUserEffectivePermissionsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(["*"]);

        var changed = await new UpdateMemberRoleCommandHandler(
                _organizations.Object, _roles.Object, _users.Object, _publisher.Object, Mock.Of<ILogger<UpdateMemberRoleCommandHandler>>())
            .Handle(new UpdateMemberRoleCommand(organization.Id, Person, after.Id) { ModifiedBy = owner }, CancellationToken.None);
        var granted = await new GrantPermissionCommandHandler(
                _organizations.Object, _applications.Object, _permissions.Object, _users.Object,
                new OrganizationGrantGuard(_organizations.Object, _permissions.Object), _publisher.Object, Mock.Of<ILogger<GrantPermissionCommandHandler>>())
            .Handle(new GrantPermissionCommand(organization.Id, Person, Application, permission.Id, null) { GrantedBy = owner, PlatformAuthorityInToken = true }, CancellationToken.None);
        var deleted = await new DeleteOrganizationCommandHandler(_organizations.Object, _publisher.Object, Mock.Of<ILogger<DeleteOrganizationCommandHandler>>())
            .Handle(new DeleteOrganizationCommand(organization.Id) { RequestedBy = owner }, CancellationToken.None);
        await new OwnedOrganizationDeletionGuard(_organizations.Object, _publisher.Object, Mock.Of<ILogger<OwnedOrganizationDeletionGuard>>())
            .EnsureDeletableAsync(owner, Administrator, CancellationToken.None);

        (changed.IsError, granted.IsError, deleted.IsError).Should().Be((false, false, false));
        _announced.Should().Equal(
            new OrganizationMemberRoleChangedEvent(organization.Id, Person, before.Id, "Viewer", after.Id, "Member", owner),
            new OrganizationMemberPermissionGrantedEvent(organization.Id, Person, Application, permission.Id, "crm:read", null, owner),
            new OrganizationDeletedEvent(organization.Id, organization.Code, organization.Name, owner, owner),
            new OrganizationDeletedEvent(organization.Id, organization.Code, organization.Name, owner, Administrator));
    }

    // ── The record ───────────────────────────────────────────────────────────

    /// <summary>Each new row: who, on whom, and what the details say.</summary>
    /// <remarks>Deliberate breaks, verified red: the old and new values swapped; the reason of the lock dropped; a catch dropped.</remarks>
    [Fact]
    public async Task EachRow_SaysWhoDidWhatToWhom_AndAFailureToWriteItReachesNobody()
    {
        var organization = Guid.NewGuid();
        var (oldRole, newRole) = (Guid.NewGuid(), Guid.NewGuid());
        async Task<AuditLogEntity> RowAsync<TEvent>(TEvent announced, Func<IAuditLogRepository, INotificationHandler<TEvent>> handler) where TEvent : INotification
        {
            AuditLogEntity? written = null;
            var log = new Mock<IAuditLogRepository>();
            log.Setup(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>())).Callback((AuditLogEntity row, CancellationToken _) => written = row);
            await handler(log.Object).Handle(announced, CancellationToken.None);

            var broken = new Mock<IAuditLogRepository>();
            broken.Setup(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
            await handler(broken.Object).Invoking(h => h.Handle(announced, CancellationToken.None)).Should().NotThrowAsync(typeof(TEvent).Name);
            return written!;
        }

        void Is(AuditLogEntity row, string action, Guid entity, Guid by, string? old, string? @new, string? details)
        {
            (row.Action, row.EntityId, row.PerformedBy, row.IsSuccess).Should().Be((action, entity, by, true));
            foreach (var (actual, expected) in new[] { (row.OldValues, old), (row.NewValues, @new), (row.AdditionalData, details) })
            {
                (actual is null).Should().Be(expected is null, action);
                if (expected is not null)
                {
                    JsonElement.DeepEquals(JsonDocument.Parse(actual!).RootElement, JsonDocument.Parse(expected).RootElement).Should().BeTrue($"{action}: {actual} against {expected}");
                }
            }
        }

        Is(await RowAsync(new UserProfileUpdatedEvent(Person, Details, Administrator), log => new UserProfileUpdatedAuditEventHandler(log, Mock.Of<ILogger<UserProfileUpdatedAuditEventHandler>>())),
            "user.updated", Person, Administrator, """{"lastName":"Doe","phoneNumber":null}""", """{"lastName":"حداد","phoneNumber":"••••233"}""", null);
        Is(await RowAsync(new UserProfileImageChangedEvent(Person, true, Administrator), log => new UserProfileImageChangedAuditEventHandler(log, Mock.Of<ILogger<UserProfileImageChangedAuditEventHandler>>())),
            "user.profile-image-changed", Person, Administrator, null, null, """{"removed":true}""");
        Is(await RowAsync(new UserActivatedEvent(Person, Administrator), log => new UserActivatedAuditEventHandler(log, Mock.Of<ILogger<UserActivatedAuditEventHandler>>())),
            "user.activated", Person, Administrator, null, null, null);
        Is(await RowAsync(new UserDeactivatedEvent(Person, Administrator), log => new UserDeactivatedAuditEventHandler(log, Mock.Of<ILogger<UserDeactivatedAuditEventHandler>>())),
            "user.deactivated", Person, Administrator, null, null, null);
        Is(await RowAsync(new OrganizationMemberRoleChangedEvent(organization, Person, oldRole, "Viewer", newRole, "Member", Administrator), log => new OrganizationMemberRoleChangedAuditEventHandler(log, Mock.Of<ILogger<OrganizationMemberRoleChangedAuditEventHandler>>())),
            "organization.member_role_changed", Person, Administrator, $$"""{"roleId":"{{oldRole}}","roleName":"Viewer"}""", $$"""{"roleId":"{{newRole}}","roleName":"Member"}""", $$"""{"organizationId":"{{organization}}"}""");
        Is(await RowAsync(new OrganizationMemberPermissionGrantedEvent(organization, Person, Application, Permission, "crm:read", null, Administrator), log => new OrganizationMemberPermissionGrantedAuditEventHandler(log, Mock.Of<ILogger<OrganizationMemberPermissionGrantedAuditEventHandler>>())),
            "organization.member_permission_granted", Person, Administrator, null, null, $$"""{"organizationId":"{{organization}}","permissionId":"{{Permission}}","permissionCode":"crm:read","expiresAt":null}""");
        var gone = await RowAsync(new OrganizationDeletedEvent(organization, "acme", "Acme", Person, Administrator), log => new OrganizationDeletedAuditEventHandler(log, Mock.Of<ILogger<OrganizationDeletedAuditEventHandler>>()));
        Is(gone, "organization.deleted", organization, Administrator, null, null, """{"code":"acme","name":"Acme"}""");
        gone.UserId.Should().Be(Person, "its owner's history shows it");

        AuditLogEntity? locked = null;
        var repository = new Mock<IAuditLogRepository>();
        repository.Setup(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>())).Callback((AuditLogEntity row, CancellationToken _) => locked = row);
        await new UserLockedAuditEventHandler(repository.Object, Mock.Of<ILogger<UserLockedAuditEventHandler>>())
            .Handle(new UserLockedEvent(Person, null, Administrator, "He said \"no\""), CancellationToken.None);
        Is(locked!, "user.locked", Person, Administrator, null, null, """{"lockoutEnd":"indefinite","reason":"He said \"no\""}""");
    }

    /// <summary>
    /// An event's handlers run one after another, so an audit row that cannot be written must not keep
    /// the person from being told, nor turn a change that is done into an error.
    /// </summary>
    /// <remarks>Deliberate break, verified red: one handler's catch dropped.</remarks>
    [Fact]
    public async Task AnAuditRowThatCannotBeWritten_StopsNothingElse()
    {
        INotification[] announced =
        [
            new UserLockedEvent(Person, null, Administrator), new UserUnlockedEvent(Person, Administrator), new UserDeletedEvent(Person, "x@example.com", Administrator),
            new RoleAssignedEvent(Person, Guid.NewGuid(), "Auditor", Administrator), new UserRoleRemovedEvent(Person, Guid.NewGuid(), "Auditor", null, Administrator),
            new UserPermissionGrantedEvent(Person, Permission, "users:read", null, null, Administrator), new UserPermissionRevokedEvent(Person, Permission, "users:read", null, Administrator),
            new UserProfileUpdatedEvent(Person, Details, Administrator), new UserProfileImageChangedEvent(Person, true, Administrator),
            new UserActivatedEvent(Person, Administrator), new UserDeactivatedEvent(Person, Administrator),
        ];
        var log = new Mock<IAuditLogRepository>();
        log.Setup(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());

        foreach (var what in announced)
        {
            var contract = typeof(INotificationHandler<>).MakeGenericType(what.GetType());
            var type = typeof(UserLockedAuditEventHandler).Assembly.GetTypes()
                .Single(t => contract.IsAssignableFrom(t) && t.Name.EndsWith("AuditEventHandler", StringComparison.Ordinal));
            var logger = Activator.CreateInstance(typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>).MakeGenericType(type));
            var handler = Activator.CreateInstance(type, log.Object, logger)!;

            var act = () => (Task)contract.GetMethod("Handle")!.Invoke(handler, [what, CancellationToken.None])!;

            await act.Should().NotThrowAsync(type.Name);
        }

        log.Verify(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>()), Times.Exactly(announced.Length));
    }

    /// <summary>
    /// The change is committed before the sessions are ended, and a second request would announce
    /// nothing: so whatever ending them does, and wherever the caller went, the act is announced.
    /// </summary>
    /// <remarks>Deliberate breaks, verified red, one each: the finally dropped; the request's token passed on.</remarks>
    [Theory]
    [InlineData("deactivate", typeof(UserDeactivatedEvent))]
    [InlineData("delete", typeof(UserDeletedEvent))]
    [InlineData("lock", typeof(UserLockedEvent))]
    public async Task AnActThatIsDone_IsAnnounced_WhateverHappensAfterIt(string act, Type announced)
    {
        var user = Account();
        _users.SetupAuthorityChange();
        _organizations.Setup(r => r.GetByOwnerAsync(Person, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _organizations.Setup(r => r.GetMemberCountsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Dictionary<Guid, int>());
        using var caller = new CancellationTokenSource();
        var revocation = new Mock<ICredentialRevocationService>();
        revocation.Setup(r => r.RevokeAllCredentialsAsync(Person, Administrator, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, Guid? _, string _, CancellationToken token) => token.CanBeCanceled.Should().BeFalse("the change is saved"))
            .ThrowsAsync(new TimeoutException());
        var dispatcher = new Mock<IDomainEventDispatcher>();
        dispatcher.Setup(d => d.DispatchEventsAsync(user, CancellationToken.None))
            .Callback((AggregateRoot root, CancellationToken _) => _announced.AddRange(root.DomainEvents)).Returns(Task.CompletedTask);

        Func<Task> request = act switch
        {
            "deactivate" => () => new DeactivateAccountCommandHandler(
                    _users.Object, AccountRules.Policy(users: _users), dispatcher.Object, revocation.Object, Mock.Of<ILogger<DeactivateAccountCommandHandler>>())
                .Handle(new DeactivateAccountCommand(Person, Administrator), caller.Token),
            "delete" => () => new DeleteUserCommandHandler(
                    _users.Object, AccountRules.Policy(users: _users),
                    new OwnedOrganizationDeletionGuard(_organizations.Object, _publisher.Object, Mock.Of<ILogger<OwnedOrganizationDeletionGuard>>()),
                    revocation.Object, _publisher.Object, Mock.Of<ILogger<DeleteUserCommandHandler>>())
                .Handle(new DeleteUserCommand(Person) { DeletedBy = Administrator }, caller.Token),
            _ => () => new LockAccountCommandHandler(
                    _users.Object, AccountRules.Policy(users: _users), revocation.Object, dispatcher.Object, PasskeyTestDoubles.Revocation(),
                    Mock.Of<ITwoFactorBindCodeRepository>(), Mock.Of<ILogger<LockAccountCommandHandler>>())
                .Handle(new LockAccountCommand(Person, "Incident", null, Administrator), caller.Token),
        };

        await request.Should().ThrowAsync<TimeoutException>("the sessions could not be ended, and whoever asked is told");
        _announced.Should().ContainSingle().Which.Should().BeOfType(announced);
    }

    /// <summary>
    /// Every act on an account, and every grant, is announced with a token its caller cannot cancel: a
    /// connection dropped right after the write would otherwise leave it unrecorded.
    /// </summary>
    [Fact]
    public void NoAct_IsAnnounced_WithTheCallersToken()
    {
        var features = Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth.Application", "Features");
        var calls = Directory.GetFiles(Path.Combine(features, "Users"), "*CommandHandler.cs", SearchOption.AllDirectories)
            .Append(Path.Combine(features, "Applications", "GrantApplicationAccess", "GrantApplicationAccessCommandHandler.cs"))
            .SelectMany(file => Regex.Matches(File.ReadAllText(file), @"(?:_publisher\.Publish|DispatchEventsAsync|PublishGrantedAsync)\((?<arguments>[^;]*)\);")
                .Select(call => (File: Path.GetFileName(file), Arguments: call.Groups["arguments"].Value.TrimEnd())))
            .ToList();

        calls.Should().HaveCountGreaterThan(15);
        calls.Should().OnlyContain(call => call.Arguments.EndsWith("CancellationToken.None"));
    }

    // ── Telling the person ───────────────────────────────────────────────────

    private readonly Mock<INotificationService> _mail = new();
    private readonly List<NotificationRequest> _sent = [];

    private AccountChangedByAdministratorNotificationEventHandler Notice(bool fails = false)
    {
        _mail.Setup(m => m.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .Callback((NotificationRequest request, CancellationToken _) => _sent.Add(request))
            .Returns(() => fails ? throw new TimeoutException() : Task.FromResult<ErrorOr<Success>>(Result.Success));
        _applications.Setup(r => r.GetByIdAsync(Application, It.IsAny<CancellationToken>())).ReturnsAsync(TestHelpers.CreateApplication(id: Application, name: "Shop"));
        _permissions.Setup(r => r.GetByIdAsync(Permission, It.IsAny<CancellationToken>())).ReturnsAsync(TestHelpers.CreatePermission(id: Permission, code: "users:read", name: "View Users"));
        var settings = new Mock<IOptionsSnapshot<EmailSettings>>();
        settings.SetupGet(s => s.Value).Returns(new EmailSettings { FrontendBaseUrl = "https://accounts.example.com" });
        return new(_users.Object, _permissions.Object, _applications.Object, _mail.Object, settings.Object, TimeProvider.System, Mock.Of<ILogger<AccountChangedByAdministratorNotificationEventHandler>>());
    }

    private static Task TellAsync(AccountChangedByAdministratorNotificationEventHandler notice, string act, Guid by) => act switch
    {
        "locked" => notice.Handle(new UserLockedEvent(Person, LockEnds, by, "Suspected fraud"), CancellationToken.None),
        "unlocked" => notice.Handle(new UserUnlockedEvent(Person, by), CancellationToken.None),
        "deactivated" => notice.Handle(new UserDeactivatedEvent(Person, by), CancellationToken.None),
        "activated" => notice.Handle(new UserActivatedEvent(Person, by), CancellationToken.None),
        "deleted" => notice.Handle(new UserDeletedEvent(Person, "x@example.com", by), CancellationToken.None),
        "updated" => notice.Handle(new UserProfileUpdatedEvent(Person, Details, by), CancellationToken.None),
        "updated picture" => notice.Handle(new UserProfileImageChangedEvent(Person, false, by), CancellationToken.None),
        "updated theme" => notice.Handle(new UserProfileUpdatedEvent(Person, [new(ProfileFields.Theme, "light", "dark")], by), CancellationToken.None),
        "role-given" => notice.Handle(new RoleAssignedEvent(Person, Guid.NewGuid(), "Auditor", by), CancellationToken.None),
        "role-removed" => notice.Handle(new UserRoleRemovedEvent(Person, Guid.NewGuid(), "Agent", Application, by), CancellationToken.None),
        "permission-given" => notice.Handle(new UserPermissionGrantedEvent(Person, Permission, "users:read", null, null, by), CancellationToken.None),
        "permission-removed" => notice.Handle(new UserPermissionRevokedEvent(Person, Permission, "users:read", Application, by), CancellationToken.None),
        _ => throw new ArgumentOutOfRangeException(nameof(act)),
    };

    public static TheoryData<string, string> Acts => new()
    {
        { "locked", "LockedUntilUtc=2026-12-22 18:05:00Z" },
        { "unlocked", "AccountLink=https://accounts.example.com/profile" },
        { "deactivated", "" },
        { "activated", "AccountLink=https://accounts.example.com/profile" },
        { "deleted", "" },
        { "updated", "NameChanged=True;PhoneChanged=True;AccountLink=https://accounts.example.com/profile" },
        { "updated picture", "PictureChanged=True;AccountLink=https://accounts.example.com/profile" },
        { "role-given", "RoleName=Auditor;AccountLink=https://accounts.example.com/profile" },
        { "role-removed", "RoleName=Agent;ApplicationName=Shop;AccountLink=https://accounts.example.com/profile" },
        { "permission-given", "PermissionName=View Users;AccountLink=https://accounts.example.com/profile" },
        { "permission-removed", "PermissionName=View Users;ApplicationName=Shop;AccountLink=https://accounts.example.com/profile" },
    };

    /// <remarks>
    /// Deliberate breaks, verified red: the link sent to somebody who cannot sign in; the reason of the
    /// lock added; the person's language not named.
    /// </remarks>
    [Theory]
    [MemberData(nameof(Acts))]
    public async Task ThePerson_IsToldWhatWasDone_InTheirLanguage_AndNeverByWhomOrWhy(string act, string says)
    {
        var user = Account();

        await TellAsync(Notice(), act, Administrator);

        var sent = _sent.Should().ContainSingle().Subject;
        (sent.TypeCode, sent.RecipientAddress, sent.RecipientUserId, sent.LanguageCode, sent.TriggeredBy)
            .Should().Be(("account-changed-by-admin", user.Email.Value, Person, "ar", Administrator));
        sent.Variables.Keys.Should().BeEquivalentTo(AccountChangedByAdministratorNotificationEventHandler.Variables);
        sent.Variables["ChangeKind"].Should().Be(act.Split(' ')[0]);
        string.Join(';', AccountChangedByAdministratorNotificationEventHandler.Variables
                .Where(name => name is not ("UserName" or "ChangeKind" or "OccurredAtUtc") && sent.Variables[name] is not (null or false))
                .Select(name => $"{name}={sent.Variables[name]}"))
            .Should().Be(says);
        sent.Variables.Values.Should().NotContain("Suspected fraud");
    }

    /// <remarks>Deliberate breaks, verified red, one each: the actor not looked at; the confirmation not looked at.</remarks>
    [Theory]
    [InlineData("their own act")]
    [InlineData("the platform's own act")]
    [InlineData("nobody's act")]
    [InlineData("an address nobody confirmed")]
    [InlineData("a change of colours")]
    public async Task NobodyIsTold_AboutTheirOwnAct_ThePlatforms_OrAtAnAddressNobodyConfirmed(string what)
    {
        Account(confirmed: what != "an address nobody confirmed");
        var by = what switch { "their own act" => Person, "the platform's own act" => WellKnownUserIds.System, "nobody's act" => Guid.Empty, _ => Administrator };

        await TellAsync(Notice(), what == "a change of colours" ? "updated theme" : "role-given", by);

        _sent.Should().BeEmpty();
    }

    [Fact]
    public async Task AFailureToTell_NeverReachesTheChange()
    {
        Account();

        await FluentActions.Awaiting(() => TellAsync(Notice(fails: true), "locked", Administrator)).Should().NotThrowAsync();

        _sent.Should().ContainSingle();
    }
}
