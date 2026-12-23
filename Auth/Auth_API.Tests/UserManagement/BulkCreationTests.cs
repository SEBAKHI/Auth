using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.Features.Users.AssignRole;
using Auth.Application.Features.Users.CheckNewAddresses;
using Auth.Application.Features.Users.Common;
using Auth.Application.Features.Users.CreatePasswordlessUser;
using Auth.Application.Features.Users.CreateUsers;
using Auth.Application.Features.Users.SendWelcomeMessage;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Application.Security;
using Auth.Application.Validators;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Modules.AuditLog.EventHandlers;
using Auth_API.Modules.UserManagement.EventHandlers;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using AuditLogEntity = Auth.Domain.Entities.AuditLog;

namespace Auth_API.Tests.UserManagement;

/// <summary>
/// Adding several people at once (owner, 2026-12-21): by the welcome message, without a password, or by manual
/// entry, each with the password the administrator hands over. Each person passes the rules of the form for one,
/// one refusal leaves the others alone, and what holds for the whole request is refused before anybody is added.
/// </summary>
public class BulkCreationTests
{
    private const string Taken = "taken@example.test";
    private static readonly Guid Administrator = Guid.NewGuid();
    private static readonly Guid Session = Guid.NewGuid();

    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IRoleRepository> _roles = new();
    private readonly Mock<IPermissionRepository> _permissions = new();
    private readonly Mock<ISender> _sender = new();
    private readonly Mock<IPublisher> _publisher = new();
    private readonly Mock<IPasswordHasher> _hasher = new();
    private readonly List<User> _saved = [];
    private readonly List<WelcomeMessageRequestedEvent> _welcomed = [];
    private bool _emailOn = true;
    private bool _proved = true;
    private bool _enforcing;

    public BulkCreationTests()
    {
        _users.Setup(r => r.TryCreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()))
            .Callback<User, CancellationToken>((user, _) => _saved.Add(user))
            .ReturnsAsync(true);
        _users.Setup(r => r.ExistsByEmailAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string email, CancellationToken _) =>
                string.Equals(email, Taken, StringComparison.OrdinalIgnoreCase)
                || _saved.Any(user => string.Equals(user.Email.Value, email, StringComparison.OrdinalIgnoreCase)));
        _permissions.Setup(r => r.GetUserEffectivePermissionsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(["*"]);
        _hasher.Setup(h => h.HashPassword(It.IsAny<string>())).Returns("hashed");
        _publisher.Setup(p => p.Publish(It.IsAny<WelcomeMessageRequestedEvent>(), It.IsAny<CancellationToken>()))
            .Callback((object welcome, CancellationToken token) =>
            {
                token.CanBeCanceled.Should().BeFalse("the account is saved: its message does not wait on the caller");
                _welcomed.Add((WelcomeMessageRequestedEvent)welcome);
            })
            .Returns(Task.CompletedTask);
        _sender.Setup(s => s.Send(It.IsAny<CreatePasswordlessUserCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<Guid>> command, CancellationToken token) => SendPasswordless((CreatePasswordlessUserCommand)command, token));
        _sender.Setup(s => s.Send(It.IsAny<AssignRoleCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<Success>)Result.Success);
        _sender.Setup(s => s.Send(It.IsAny<HashNewAccountPasswordsCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<IReadOnlyList<ErrorOr<string>>>> command, CancellationToken token) =>
                Hashing().Handle((HashNewAccountPasswordsCommand)command, token));
    }

    /// <summary>The pipeline as MediatR runs it for one person: the validator, then the handler.</summary>
    private async Task<ErrorOr<Guid>> SendPasswordless(CreatePasswordlessUserCommand command, CancellationToken token)
    {
        var invalid = new CreatePasswordlessUserCommandValidator().Validate(command).Errors.FirstOrDefault();
        return invalid is not null
            ? ValidationFailures.ToError(invalid)
            : await new CreatePasswordlessUserCommandHandler(Writer()).Handle(command, token);
    }

    private NewAccountWriter Writer() => new(
        _users.Object, TestHelpers.CreatePassingReservationGuard(), Mock.Of<IPendingRegistrationConsumer>(),
        Mock.Of<IDomainEventDispatcher>(), NullLogger<NewAccountWriter>.Instance);

    private BulkAccountCreation Creation() => new(
        _roles.Object, _permissions.Object, Held.GrantGuard(_permissions), new PlatformGrantProof(GrantProofs.Guard(_proved).Object),
        TestHelpers.CreatePlatformMfaPolicy(enforce: _enforcing), _sender.Object,
        _publisher.Object, TestHelpers.CreateOptions(new EmailSettings { Enabled = _emailOn }));

    private CreateUsersWithWelcomeCommandHandler Welcome() => new(Creation(), _sender.Object);

    private CreateUsersCommandHandler Manual() => new(Creation(), Writer(), _sender.Object);

    private HashNewAccountPasswordsCommandHandler Hashing() => new(new NewAccountPassword(
        _hasher.Object, new PasswordValidator(TestHelpers.CreateOptions(TestHelpers.CreatePasswordSettings())),
        TestHelpers.CreatePassingBreachEvaluator()));

    private static NewAccount Person(string email, string? password = null, Guid? roleId = null) =>
        new(email, "Rana", "Haddad", password, null, "ar", null, AccountType.Team, roleId);

    private Guid RoleThat(bool atPlatform, params string[] codes)
    {
        var role = TestHelpers.CreateRole(applicationId: atPlatform ? null : Guid.NewGuid());
        _roles.Setup(r => r.GetByIdAsync(role.Id, It.IsAny<CancellationToken>())).ReturnsAsync(role);
        _permissions.Setup(r => r.GetRolePermissionsAsync(role.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(codes.Select(code => TestHelpers.CreatePermission(code: code)).ToList());
        return role.Id;
    }

    private static CreateUsersWithWelcomeCommand WelcomeOf(params NewAccount[] people) =>
        new(people) { CreatedBy = Administrator, ActorSessionId = Session };

    private static CreateUsersCommand ManualOf(params NewAccount[] people) =>
        new(people, RequirePasswordChange: true) { CreatedBy = Administrator, ActorSessionId = Session };

    // ── The welcome message ──────────────────────────────────────────────────

    /// <remarks>Deliberate break, verified red: the check on email sending dropped.</remarks>
    [Fact]
    public async Task WithEmailSendingOff_NobodyIsAdded_ForNobodyCouldSignIn()
    {
        _emailOn = false;

        var welcome = await Welcome().Handle(WelcomeOf(Person("a@example.test")), CancellationToken.None);
        var manual = await Manual().Handle(ManualOf(Person("b@example.test", "Strong-Pass-1!")), CancellationToken.None);

        welcome.FirstError.Should().Be(UserErrors.SignInNeedsEmailSending);
        manual.FirstError.Should().Be(UserErrors.SignInNeedsEmailSending);
        _saved.Should().BeEmpty();
        _welcomed.Should().BeEmpty();
    }

    /// <summary>The mailbox alone opens an account without a password, so it never holds the platform.</summary>
    /// <remarks>Deliberate break, verified red: the refusal of a platform role dropped.</remarks>
    [Fact]
    public async Task AWelcomeThatGivesPlatformAuthority_IsRefusedForTheWholeRequest()
    {
        var admin = RoleThat(atPlatform: true, "users:read");

        var result = await Welcome().Handle(WelcomeOf(Person("a@example.test"), Person("b@example.test", roleId: admin)), CancellationToken.None);

        result.FirstError.Should().Be(UserErrors.WelcomeCannotGivePlatformAuthority);
        _saved.Should().BeEmpty();
    }

    [Fact]
    public async Task AWelcome_MayGiveARoleInsideAnApplication_OrAPlatformRoleThatCarriesNothing()
    {
        var inApplication = RoleThat(atPlatform: false, "shop:orders:read");
        var empty = RoleThat(atPlatform: true);

        var result = await Welcome().Handle(
            WelcomeOf(Person("a@example.test", roleId: inApplication), Person("b@example.test", roleId: empty)), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.Created.Should().HaveCount(2);
    }

    /// <remarks>Deliberate breaks, verified red: the welcome asked for a refused person too; the role asked of a refused one.</remarks>
    [Fact]
    public async Task EachPersonIsAddedOnItsOwn_TheRefusedOnesSayWhy_AndOnlyTheAddedAreWelcomed()
    {
        var role = RoleThat(atPlatform: false, "shop:orders:read");
        _sender.Setup(s => s.Send(It.Is<AssignRoleCommand>(c => c.RoleId == role), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<Success>)UserErrors.RoleAlreadyAssigned("Shop"));

        var result = await Welcome().Handle(WelcomeOf(
            Person("one@example.test"),
            Person(Taken, roleId: role),
            Person("not an address"),
            Person("ONE@example.test"),
            Person("two@example.test", roleId: role)), CancellationToken.None);

        result.Value.Refused.Select(refused => (refused.Index, refused.Error.Code)).Should().Equal(
            (1, "User.DuplicateEmail"), (2, EmailErrors.InvalidFormat.Code), (3, "User.DuplicateEmail"));
        result.Value.Created.Select(created => created.Index).Should().Equal(0, 4);
        result.Value.Created[1].RoleError!.Value.Code.Should().Be("User.RoleAlreadyAssigned", "the account exists, and says why its role does not");
        _sender.Verify(s => s.Send(It.IsAny<AssignRoleCommand>(), It.IsAny<CancellationToken>()), Times.Once());
        _saved.Should().OnlyContain(user => user.PasswordHash == null, "the welcome message adds no password");
        _saved.Should().OnlyContain(user => user.PreferredLanguage == "ar", "the message goes out in the language chosen for the person");
        _welcomed.Select(welcome => welcome.UserId).Should().Equal(result.Value.Created.Select(created => created.UserId));
        _welcomed.Should().OnlyContain(welcome => welcome.RequestedBy == Administrator);
    }

    [Fact]
    public async Task AMissingName_StaysEmpty_ForThePersonToFillIn()
    {
        await Welcome().Handle(WelcomeOf(new NewAccount("a@example.test", null, null, null, null, null, null, AccountType.User, null)), CancellationToken.None);

        _saved.Should().ContainSingle().Which.Should().Match<User>(user =>
            user.FirstName == string.Empty && user.LastName == string.Empty && user.AccountType == AccountType.User && user.NameToShow == "a@example.test");
    }

    [Fact]
    public async Task ACallerWhoLeaves_StopsTheBatchBetweenTwoPeople_NeverInsideOne()
    {
        using var caller = new CancellationTokenSource();
        _publisher.Setup(p => p.Publish(It.IsAny<WelcomeMessageRequestedEvent>(), It.IsAny<CancellationToken>()))
            .Callback(caller.Cancel).Returns(Task.CompletedTask);

        var act = () => Welcome().Handle(WelcomeOf(Person("a@example.test"), Person("b@example.test")), caller.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _saved.Should().ContainSingle("the first was added and welcomed in full; the second was never begun");
    }

    // ── The manual entry ─────────────────────────────────────────────────────

    /// <remarks>Deliberate break, verified red: the proof asked after the accounts.</remarks>
    [Fact]
    public async Task APlatformRole_AsksForTheProofOnce_BeforeAnybodyIsAdded()
    {
        _proved = false;
        var admin = RoleThat(atPlatform: true, "users:read");

        var result = await Manual().Handle(ManualOf(Person("a@example.test", "Strong-Pass-1!", admin)), CancellationToken.None);

        result.FirstError.Code.Should().Be(AuthErrors.ReauthenticationRequired.Code);
        _saved.Should().BeEmpty();
    }

    /// <summary>
    /// While two-step verification is required of platform administrators, a new account, which has none,
    /// cannot hold the platform: refused before anybody is added, not as twenty accounts without their role.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the check dropped, so each role is refused after its account exists.</remarks>
    [Fact]
    public async Task UnderTwoFactorEnforcement_APlatformRole_IsRefusedBeforeAnybodyIsAdded()
    {
        _enforcing = true;
        var admin = RoleThat(atPlatform: true, "users:read");
        var inApplication = RoleThat(atPlatform: false, "shop:orders:read");

        var refused = await Manual().Handle(ManualOf(Person("a@example.test", "Strong-Pass-1!", admin)), CancellationToken.None);
        var allowed = await Manual().Handle(ManualOf(Person("b@example.test", "Strong-Pass-1!", inApplication)), CancellationToken.None);

        refused.FirstError.Should().Be(TwoFactorErrors.RequiredForPlatformGrant);
        allowed.IsError.Should().BeFalse("a role inside an application is no platform authority");
        _saved.Select(user => user.Email.Value).Should().Equal("b@example.test");
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task TheOptions_SayWhetherANewAccountMayHoldThePlatform(bool enforcing, bool atCreation)
    {
        var options = await new Auth.Application.Features.Users.GetUserCreationOptions.GetUserCreationOptionsQueryHandler(
                TestHelpers.CreateOptions(new EmailSettings()), TestHelpers.CreatePlatformMfaPolicy(enforce: enforcing))
            .Handle(new Auth.Application.Features.Users.GetUserCreationOptions.GetUserCreationOptionsQuery(), CancellationToken.None);

        options.Value.PlatformRolesAtCreation.Should().Be(atCreation);
    }

    [Fact]
    public void ThePeopleOfABatch_NeverPrintTheirPassword()
    {
        var person = Person("a@example.test", "Secret-Pass-1!");
        var request = new Auth_API.Modules.UserManagement.Contracts.NewAccountRequest("a@example.test", Password: "Secret-Pass-1!");

        person.ToString().Should().NotContain("Secret").And.Contain("a@example.test");
        request.ToString().Should().NotContain("Secret").And.Contain("a@example.test");
    }

    [Fact]
    public async Task ARoleThatDoesNotExist_IsRefusedForTheWholeRequest()
    {
        var result = await Manual().Handle(ManualOf(Person("a@example.test", "Strong-Pass-1!", Guid.NewGuid())), CancellationToken.None);

        result.FirstError.Type.Should().Be(ErrorType.NotFound);
        _saved.Should().BeEmpty();
    }

    /// <remarks>Deliberate breaks, verified red: the shared rules not read; the policy not asked; the change at first sign-in dropped.</remarks>
    [Fact]
    public async Task EachPerson_MeetsTheRulesOfTheFormForOne_AndIsAskedToChangeThePassword()
    {
        var result = await Manual().Handle(ManualOf(
            Person("a@example.test", "Strong-Pass-1!"),
            Person("b@example.test", "short"),
            Person("c@example.test", null),
            new NewAccount("d@example.test", null, "Haddad", "Strong-Pass-1!", null, null, null, AccountType.Team, null)), CancellationToken.None);

        result.Value.Created.Select(created => created.Index).Should().Equal(0);
        result.Value.Refused.Select(refused => refused.Index).Should().Equal(1, 2, 3);
        result.Value.Refused.Select(refused => refused.Error.Code).Should().Contain([PasswordErrors.Required.Code, UserErrors.FirstNameRequired.Code]);
        result.Value.Refused[1].Error.Metadata![ErrorMetadataKeys.Property].Should().Be("Password", "the refusal names the member it came in");
        _saved.Should().ContainSingle().Which.Should().Match<User>(user => user.PasswordHash == "hashed" && user.MustChangePassword);
        _welcomed.Should().BeEmpty("the administrator hands these passwords over");
    }

    /// <summary>Everybody is checked before anything is hashed, and only the passwords of those who pass are.</summary>
    [Fact]
    public async Task TheManualEntry_HashesTogether_ThePasswordsOfThoseWhoPassed_AndAsksTheBreachCorpusBeforeItsPermit()
    {
        HashNewAccountPasswordsCommand? hashing = null;
        _sender.Setup(s => s.Send(It.IsAny<HashNewAccountPasswordsCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<IReadOnlyList<ErrorOr<string>>>> command, CancellationToken token) =>
            {
                _saved.Should().BeEmpty("nobody is saved before every password is hashed");
                hashing.Should().BeNull("one request, so one permit, for all of them");
                hashing = (HashNewAccountPasswordsCommand)command;
                return Hashing().Handle(hashing, token);
            });

        var result = await Manual().Handle(ManualOf(
            Person("a@example.test", "One-Pass-1!"), Person(Taken, "Taken-Pass-1!"), Person("b@example.test", "Two-Pass-2!"), Person("c@example.test")), CancellationToken.None);

        ICandidatePasswordRequest asked = hashing!;
        asked.CandidatePassword.Should().BeNull();
        asked.CandidatePasswords.Should().Equal("One-Pass-1!", "Two-Pass-2!");
        result.Value.Created.Select(created => created.Index).Should().Equal(0, 2);
        result.Value.Refused.Select(refused => (refused.Index, refused.Error.Code)).Should().Equal(
            (1, "User.DuplicateEmail"), (3, PasswordErrors.Required.Code));
    }

    [Fact]
    public async Task WithNobodyLeftToAdd_NothingIsHashed()
    {
        var result = await Manual().Handle(ManualOf(Person(Taken, "Strong-Pass-1!")), CancellationToken.None);

        result.Value.Refused.Should().ContainSingle();
        _sender.Verify(s => s.Send(It.IsAny<HashNewAccountPasswordsCommand>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>One address twice in a batch: the first person has it, and the second is refused as any duplicate is.</summary>
    [Fact]
    public async Task OneAddressTwice_AddsTheFirst_AndRefusesTheSecond()
    {
        _users.Setup(r => r.TryCreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((User user, CancellationToken _) =>
            {
                if (_saved.Any(saved => saved.Email.Value == user.Email.Value)) return false;
                _saved.Add(user);
                return true;
            });

        var result = await Manual().Handle(ManualOf(Person("a@example.test", "One-Pass-1!"), Person("a@example.test", "Two-Pass-2!")), CancellationToken.None);

        result.Value.Created.Should().ContainSingle().Which.Index.Should().Be(0);
        result.Value.Refused.Should().ContainSingle().Which.Error.Code.Should().Be("User.DuplicateEmail");
        _saved.Should().ContainSingle();
    }

    /// <summary>
    /// OI-341 T6, through the real gate: a busy server refuses the whole batch and adds nobody, and once it answers,
    /// the permit is back before the first account is written, so other requests never wait for its writes.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the markers back on the batch itself.</remarks>
    [Fact]
    public async Task TheManualEntry_HoldsNoPermitWhileItSaves_AndABusyServerAddsNobody()
    {
        await using var full = await FullArgon2idGate.CreateAsync();
        var refusal = new RecordingCapacityRefusal();
        await using var hashing = Argon2idGatePipeline.Over(full.Gate, refusal, Hashing());
        await using var batch = Argon2idGatePipeline.Over(full.Gate, refusal, Manual());
        _sender.Setup(s => s.Send(It.IsAny<HashNewAccountPasswordsCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<IReadOnlyList<ErrorOr<string>>>> command, CancellationToken token) =>
                hashing.GetRequiredService<ISender>().Send(command, token));
        var freeAtWrite = new List<bool>();
        _users.Setup(r => r.TryCreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()))
            .Returns(async (User user, CancellationToken _) =>
            {
                var permit = full.Gate.TryEnterAsync(CancellationToken.None);
                freeAtWrite.Add(permit.IsCompleted);
                if (permit.IsCompleted) (await permit)?.Dispose();
                _saved.Add(user);
                return true;
            });
        var request = ManualOf(Person("a@example.test", "One-Pass-1!"), Person("b@example.test", "Two-Pass-2!"));

        var refused = await batch.GetRequiredService<ISender>().Send(request);

        refused.IsError.Should().BeTrue();
        refusal.Refusals.Should().Be(1, "the API answers it with 429 and Retry-After");
        _saved.Should().BeEmpty("the whole batch is refused before anybody is added");
        _hasher.Verify(h => h.HashPassword(It.IsAny<string>()), Times.Never);

        await full.OpenAsync();
        var adding = batch.GetRequiredService<ISender>().Send(request);
        await Task.WhenAny(adding, Task.Delay(TimeSpan.FromSeconds(10)));
        adding.IsCompleted.Should().BeTrue("the batch holds no permit of its own, so its hashing never waits for the batch itself");
        var added = await adding;

        added.Value.Created.Should().HaveCount(2);
        freeAtWrite.Should().Equal([true, true], "the only permit is free at each write");
    }

    /// <summary>A caller who leaves while the passwords are hashed gives the permit back, and nobody is added.</summary>
    [Fact]
    public async Task ACallerWhoLeavesWhilePasswordsAreHashed_AddsNobody()
    {
        using var caller = new CancellationTokenSource();
        _hasher.Setup(h => h.HashPassword(It.IsAny<string>())).Callback(caller.Cancel).Returns("hashed");

        var act = () => Manual().Handle(ManualOf(Person("a@example.test", "One-Pass-1!"), Person("b@example.test", "Two-Pass-2!")), caller.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _hasher.Verify(h => h.HashPassword(It.IsAny<string>()), Times.Once, "the second password is never hashed");
        _saved.Should().BeEmpty();
    }

    // ── The size of one request ──────────────────────────────────────────────

    [Theory]
    [InlineData(0, false)]
    [InlineData(20, true)]
    [InlineData(21, false)]
    public void TheManualEntry_TakesTwentyAtMost(int count, bool valid) =>
        new CreateUsersCommandValidator().Validate(ManualOf(Enumerable.Range(0, count).Select(i => Person($"{i}@example.test", "Strong-Pass-1!")).ToArray()))
            .IsValid.Should().Be(valid);

    [Theory]
    [InlineData(0, false)]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public void TheWelcomeMessage_TakesAHundredAtMost(int count, bool valid)
    {
        var result = new CreateUsersWithWelcomeCommandValidator().Validate(WelcomeOf(Enumerable.Range(0, count).Select(i => Person($"{i}@example.test")).ToArray()));

        result.IsValid.Should().Be(valid);
        if (!valid) result.Errors.Should().ContainSingle().Which.ErrorCode.Should().Be(UserErrors.BulkCreationOutOfRange.Code);
    }

    // ── Shared pieces ────────────────────────────────────────────────────────

    /// <summary>Two requests adding the same address at once: the second is refused like any duplicate, never an error.</summary>
    [Fact]
    public async Task AnAddressSavedByAnotherRequestFirst_IsADuplicate_AndRecordsNothing()
    {
        var dispatcher = new Mock<IDomainEventDispatcher>();
        _users.Setup(r => r.TryCreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var writer = new NewAccountWriter(_users.Object, TestHelpers.CreatePassingReservationGuard(), Mock.Of<IPendingRegistrationConsumer>(),
            dispatcher.Object, NullLogger<NewAccountWriter>.Instance);

        var result = await writer.WriteAsync(TestHelpers.CreateUser(email: "raced@example.test"), CancellationToken.None);

        result.FirstError.Code.Should().Be("User.DuplicateEmail");
        dispatcher.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TheCheck_SaysOfEachAddress_WhatSavingWouldSay()
    {
        var result = await new CheckNewAddressesQueryHandler(Writer()).Handle(
            new CheckNewAddressesQuery(["free@example.test", Taken, "not an address", ""]), CancellationToken.None);

        result.Value.Select(check => check.State).Should().Equal(
            AddressState.Available, AddressState.Taken, AddressState.Invalid, AddressState.Invalid);
        _saved.Should().BeEmpty("the check writes nothing");
    }

    // ── The welcome message again ────────────────────────────────────────────

    private static readonly DateTimeOffset Now = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
    private readonly Mock<INotificationOutboxRepository> _deliveries = new();

    private SendWelcomeMessageCommandHandler Resend() => new(
        _users.Object, _deliveries.Object, _publisher.Object, new FixedTimeProvider(Now),
        TestHelpers.CreateOptions(new EmailSettings { Enabled = _emailOn }));

    /// <summary>
    /// OI-341 T5: one welcome message an hour per account, by the delivery log, whichever request sent the last one.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the question to the delivery log dropped.</remarks>
    [Theory]
    [InlineData(5, false)]
    [InlineData(59, false)]
    [InlineData(61, true)]
    [InlineData(null, true)]
    public async Task TheWelcomeAgain_GoesOnceAnHourPerAccount(int? minutesSinceTheLast, bool goes)
    {
        var user = TestHelpers.CreateUser(passwordHash: null);
        var other = TestHelpers.CreateUser(passwordHash: null);
        foreach (var account in new[] { user, other })
        {
            _users.Setup(r => r.GetByIdAsync(account.Id, It.IsAny<CancellationToken>())).ReturnsAsync(account);
        }

        _deliveries.Setup(r => r.HasMessageSinceAsync(NotificationTypeCodes.AccountCreatedByAdmin, user.Id, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid _, DateTime since, CancellationToken _) =>
                minutesSinceTheLast is { } minutes && Now.UtcDateTime.AddMinutes(-minutes) >= since);

        var again = await Resend().Handle(new SendWelcomeMessageCommand(user.Id) { RequestedBy = Administrator }, CancellationToken.None);
        var toAnother = await Resend().Handle(new SendWelcomeMessageCommand(other.Id) { RequestedBy = Administrator }, CancellationToken.None);

        (again.IsError ? again.FirstError.Code : "sent").Should().Be(goes ? "sent" : UserErrors.WelcomeSentRecently.Code);
        toAnother.IsError.Should().BeFalse("the hour is each account's own");
        _welcomed.Select(welcome => welcome.UserId).Should().Equal(goes ? [user.Id, other.Id] : [other.Id]);
    }

    /// <remarks>Deliberate breaks, verified red: a locked account sent the message; one with a password sent it.</remarks>
    [Theory]
    [InlineData("off")]
    [InlineData("gone")]
    [InlineData("locked")]
    [InlineData("deactivated")]
    [InlineData("a password")]
    [InlineData("signed in")]
    [InlineData("active")]
    public async Task TheWelcomeAgain_IsSentOnlyWhereItLeadsToASignIn(string state)
    {
        var user = TestHelpers.CreateUser(
            status: state switch { "locked" => UserStatus.Locked, "deactivated" => UserStatus.Inactive, _ => UserStatus.Active },
            passwordHash: state == "a password" ? "hashed" : null);
        if (state == "signed in") user.RecordSuccessfulLogin(Auth.Domain.ValueObjects.AuthenticationMethods.EmailCode);
        _emailOn = state != "off";
        _users.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(state == "gone" ? null : user);

        var result = await Resend().Handle(new SendWelcomeMessageCommand(user.Id) { RequestedBy = Administrator }, CancellationToken.None);

        (result.IsError ? result.FirstError.Code : "sent").Should().Be(state switch
        {
            "off" => UserErrors.SignInNeedsEmailSending.Code,
            "gone" => "User.NotFound",
            "locked" or "deactivated" => UserErrors.WelcomeNeedsActiveAccount.Code,
            "a password" or "signed in" => UserErrors.WelcomeNotAwaited.Code,
            _ => "sent",
        });
        _welcomed.Should().HaveCount(state == "active" ? 1 : 0);
    }

    /// <summary>
    /// The manual entry's twenty passwords are asked about together: one after another, a slow range service
    /// would hold the request for twenty of its deadlines before it even takes its permit.
    /// </summary>
    /// <remarks>Deliberate break, verified red: asked one after another.</remarks>
    [Fact]
    public async Task TheBreachCorpus_IsAskedAboutEveryPasswordAtOnce()
    {
        var started = 0;
        var gate = new TaskCompletionSource();
        var evaluator = new Mock<IPasswordBreachEvaluator>();
        evaluator.Setup(e => e.PrefetchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async () => { Interlocked.Increment(ref started); await gate.Task; });
        var behavior = new Auth.Application.Behaviors.PasswordBreachCheckBehavior<HashNewAccountPasswordsCommand, ErrorOr<IReadOnlyList<ErrorOr<string>>>>(evaluator.Object);

        var running = behavior.Handle(
            new HashNewAccountPasswordsCommand(["One-Pass-1!", "Two-Pass-2!", "One-Pass-1!"]),
            _ => Task.FromResult<ErrorOr<IReadOnlyList<ErrorOr<string>>>>(new List<ErrorOr<string>>()),
            CancellationToken.None);

        started.Should().Be(2, "both distinct passwords are asked about before either answers");
        gate.SetResult();
        await running;
    }

    // ── What the request starts ──────────────────────────────────────────────

    [Fact]
    public async Task TheMessage_GoesToTheAddressNobodyConfirmedYet_InThePersonsLanguage_WithTheTwoLinks()
    {
        var user = TestHelpers.CreateUser(email: "new@example.test", emailConfirmed: false, preferredLanguage: "ar");
        _users.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        NotificationRequest? sent = null;
        var notifications = new Mock<INotificationService>();
        notifications.Setup(n => n.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .Callback<NotificationRequest, CancellationToken>((request, _) => sent = request)
            .ReturnsAsync((ErrorOr<Success>)Result.Success);
        var handler = new WelcomeMessageNotificationEventHandler(_users.Object, notifications.Object,
            TestHelpers.CreateOptions(new EmailSettings { FrontendBaseUrl = "https://accounts.example.test/" }),
            NullLogger<WelcomeMessageNotificationEventHandler>.Instance);

        await handler.Handle(new WelcomeMessageRequestedEvent(user.Id, Administrator), CancellationToken.None);

        sent!.TypeCode.Should().Be(NotificationTypeCodes.AccountCreatedByAdmin);
        sent.RecipientAddress.Should().Be("new@example.test");
        sent.LanguageCode.Should().Be("ar");
        sent.TriggeredBy.Should().Be(Administrator);
        sent.Variables.Keys.Should().BeEquivalentTo(WelcomeMessageNotificationEventHandler.Variables);
        sent.Variables["SignInLink"].Should().Be("https://accounts.example.test/login");
        sent.Variables["ManageSecurityLink"].Should().Be("https://accounts.example.test/profile?tab=security");
    }

    [Fact]
    public async Task ARecordThatCannotBeWritten_OrAMessageThatCannotBeSent_StopsNothing()
    {
        var log = new Mock<IAuditLogRepository>();
        log.Setup(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
        _users.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
        var welcome = new WelcomeMessageRequestedEvent(Guid.NewGuid(), Administrator);

        var audit = () => new WelcomeMessageRequestedAuditEventHandler(log.Object, NullLogger<WelcomeMessageRequestedAuditEventHandler>.Instance)
            .Handle(welcome, CancellationToken.None);
        var mail = () => new WelcomeMessageNotificationEventHandler(_users.Object, Mock.Of<INotificationService>(),
                TestHelpers.CreateOptions(new EmailSettings()), NullLogger<WelcomeMessageNotificationEventHandler>.Instance)
            .Handle(welcome, CancellationToken.None);

        await audit.Should().NotThrowAsync();
        await mail.Should().NotThrowAsync();
    }

    [Fact]
    public async Task EachSending_IsRecorded_AsTheAdministratorsAct()
    {
        AuditLogEntity? row = null;
        var log = new Mock<IAuditLogRepository>();
        log.Setup(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>()))
            .Callback<AuditLogEntity, CancellationToken>((written, _) => row = written)
            .Returns(Task.CompletedTask);
        var person = Guid.NewGuid();

        await new WelcomeMessageRequestedAuditEventHandler(log.Object, NullLogger<WelcomeMessageRequestedAuditEventHandler>.Instance)
            .Handle(new WelcomeMessageRequestedEvent(person, Administrator), CancellationToken.None);

        row!.Action.Should().Be(AuditActions.UserWelcomeSent);
        (row.UserId, row.PerformedBy).Should().Be((person, Administrator));
    }
}
