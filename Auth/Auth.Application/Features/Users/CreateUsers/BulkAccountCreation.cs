using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Application.Features.Users.AssignRole;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Options;

namespace Auth.Application.Features.Users.CreateUsers;

/// <summary>
/// What the two batches share: the refusals that hold for the whole request, and the loop that adds
/// each person through the command an administrator uses for one, then gives the role through the
/// command that gives one role to one person. Their checks and records are those commands', never a copy.
/// </summary>
/// <remarks>
/// One person at a time, on one database scope; the validators bound the loop (20 and 100). A refusal
/// leaves the others alone. From the moment an account is saved nothing of it waits on the caller: the
/// request's token is honoured between two people only.
/// </remarks>
public class BulkAccountCreation
{
    private readonly IRoleRepository _roleRepository;
    private readonly IPermissionRepository _permissionRepository;
    private readonly PermissionGrantGuard _grantGuard;
    private readonly PlatformGrantProof _grantProof;
    private readonly IPlatformMfaPolicy _platformMfaPolicy;
    private readonly ISender _sender;
    private readonly IPublisher _publisher;
    private readonly EmailSettings _emailSettings;

    public BulkAccountCreation(
        IRoleRepository roleRepository,
        IPermissionRepository permissionRepository,
        PermissionGrantGuard grantGuard,
        PlatformGrantProof grantProof,
        IPlatformMfaPolicy platformMfaPolicy,
        ISender sender,
        IPublisher publisher,
        IOptionsSnapshot<EmailSettings> emailSettings)
    {
        _roleRepository = roleRepository;
        _permissionRepository = permissionRepository;
        _grantGuard = grantGuard;
        _grantProof = grantProof;
        _platformMfaPolicy = platformMfaPolicy;
        _sender = sender;
        _publisher = publisher;
        _emailSettings = emailSettings.Value;
    }

    /// <summary>
    /// Every account added here signs in the first time with a code sent to its address: the
    /// address is confirmed by it. With email sending off nothing could deliver one.
    /// </summary>
    public ErrorOr<Success> EnsureEmailSending() =>
        _emailSettings.Enabled ? Result.Success : UserErrors.SignInNeedsEmailSending;

    /// <summary>
    /// The roles the batch gives, once each: <c>Role.NotFound</c> for one that does not exist. Read before
    /// anybody is added, so one refusal answers for the request instead of one per person.
    /// </summary>
    public async Task<ErrorOr<IReadOnlyList<(Role Role, IReadOnlyList<Permission> Permissions)>>> ReadRolesAsync(
        IEnumerable<NewAccount> people, CancellationToken cancellationToken)
    {
        var roles = new List<(Role, IReadOnlyList<Permission>)>();
        foreach (var roleId in people.Select(person => person.RoleId).OfType<Guid>().Distinct())
        {
            if (await _roleRepository.GetByIdAsync(roleId, cancellationToken) is not { } role)
            {
                return RoleErrors.NotFound(roleId);
            }

            roles.Add((role, (await _permissionRepository.GetRolePermissionsAsync(role.Id, cancellationToken)).ToList()));
        }

        return roles;
    }

    /// <summary>
    /// Whether the administrator may give every role the batch gives, with no end as it gives them.
    /// Refused here for the whole request: refused per person afterwards, every account would exist
    /// without its role.
    /// </summary>
    public Task<ErrorOr<Success>> EnsureMayGiveAsync(
        Guid actorId,
        IEnumerable<(Role Role, IReadOnlyList<Permission> Permissions)> roles,
        CancellationToken cancellationToken) =>
        _grantGuard.EnsureCanGrantAsync(
            actorId,
            roles.SelectMany(held => PermissionGrantGuard.CodesOf(held.Permissions, insideApplication: held.Role.ApplicationId is not null)),
            grantEndsAt: null,
            cancellationToken);

    /// <summary>
    /// Whether the role reaches the platform and carries something: the grants that ask the giver for a
    /// recent proof (<see cref="PlatformGrantProof"/>), and the ones an account without a password never gets.
    /// </summary>
    public static bool GivesPlatformAuthority(Role role, IEnumerable<Permission> permissions) =>
        role.ApplicationId is null && permissions.Any(permission => permission.IsActive);

    /// <summary>
    /// While two-step verification is required of platform administrators (<c>TwoFactor:EnforceForPlatformAdmins</c>),
    /// an account that has none cannot be given authority over the platform, and a new account has none. Refused
    /// here for the whole request: refused per person afterwards, every account would exist without its role.
    /// </summary>
    public ErrorOr<Success> EnsureNewAccountsMayHold(IEnumerable<(Role Role, IReadOnlyList<Permission> Permissions)> roles) =>
        _platformMfaPolicy.IsEnforcing && roles.Any(held => GivesPlatformAuthority(held.Role, held.Permissions))
            ? TwoFactorErrors.RequiredForPlatformGrant
            : Result.Success;

    /// <summary>One proof for the whole request, before anybody is added, when a role needs it.</summary>
    public async Task<ErrorOr<Success>> EnsureProvedAsync(
        Guid actorId,
        Guid? actorSessionId,
        IEnumerable<(Role Role, IReadOnlyList<Permission> Permissions)> roles,
        CancellationToken cancellationToken)
    {
        foreach (var (role, permissions) in roles)
        {
            var proved = await _grantProof.EnsureProvedAsync(
                actorId, actorSessionId, atPlatformScope: role.ApplicationId is null, permissions, cancellationToken);
            if (proved.IsError)
            {
                return proved.Errors;
            }
        }

        return Result.Success;
    }

    /// <summary>
    /// Adds each person, gives the role, and, for the welcome message, asks for it to be sent.
    /// </summary>
    /// <param name="people">The people, in the request's order.</param>
    /// <param name="add">Adds one person, given their place in the request too, and no way to be cancelled.</param>
    /// <param name="actorId">The administrator.</param>
    /// <param name="actorSessionId">Their session, for the role's own proof.</param>
    /// <param name="welcome">Whether each account added is sent the welcome message.</param>
    /// <param name="cancellationToken">The request's, honoured between two people.</param>
    public async Task<BulkCreationResult> RunAsync(
        IReadOnlyList<NewAccount> people,
        Func<NewAccount, int, Task<ErrorOr<Guid>>> add,
        Guid actorId,
        Guid? actorSessionId,
        bool welcome,
        CancellationToken cancellationToken)
    {
        var created = new List<CreatedAccount>();
        var refused = new List<RefusedAccount>();

        for (var index = 0; index < people.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var person = people[index];

            var added = await add(person, index);
            if (added.IsError)
            {
                refused.Add(new RefusedAccount(index, added.FirstError));
                continue;
            }

            Error? roleError = null;
            if (person.RoleId is { } roleId)
            {
                var given = await _sender.Send(
                    new AssignRoleCommand(added.Value, roleId) { AssignedBy = actorId, ActorSessionId = actorSessionId },
                    CancellationToken.None);
                roleError = given.IsError ? given.FirstError : null;
            }

            if (welcome)
            {
                await _publisher.Publish(new WelcomeMessageRequestedEvent(added.Value, actorId), CancellationToken.None);
            }

            created.Add(new CreatedAccount(index, added.Value, roleError));
        }

        return new BulkCreationResult(created, refused);
    }
}
