using Auth.Application.Common;
using Auth.Domain.Interfaces.Repositories;
using Auth.Application.DTOs;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.UpdateUser;

/// <summary>
/// Handler for updating an existing user.
/// </summary>
public class UpdateUserCommandHandler : IRequestHandler<UpdateUserCommand, ErrorOr<UserDto>>
{
    private readonly IUserRepository _userRepository;
    private readonly IRoleRepository _roleRepository;
    private readonly IPermissionRepository _permissionRepository;
    private readonly AccountActionPolicy _accountActionPolicy;
    private readonly IPublisher _publisher;
    private readonly ILogger<UpdateUserCommandHandler> _logger;

    public UpdateUserCommandHandler(
        IUserRepository userRepository,
        IRoleRepository roleRepository,
        IPermissionRepository permissionRepository,
        AccountActionPolicy accountActionPolicy,
        IPublisher publisher,
        ILogger<UpdateUserCommandHandler> logger)
    {
        _userRepository = userRepository;
        _roleRepository = roleRepository;
        _permissionRepository = permissionRepository;
        _accountActionPolicy = accountActionPolicy;
        _publisher = publisher;
        _logger = logger;
    }

    public async Task<ErrorOr<UserDto>> Handle(UpdateUserCommand request, CancellationToken cancellationToken)
    {
        var user = await _userRepository.GetByIdAsync(request.Id, cancellationToken);
        if (user == null)
        {
            return UserErrors.NotFound(request.Id);
        }

        // The account rules: never the system account, and another account only by
        // an administrator who covers it (its email address is how it signs in).
        var allowed = await _accountActionPolicy.EnsureAllowedAsync(
            new AccountActionRequest(request.ModifiedBy, user.Id, AccountAction.Update), cancellationToken);
        if (allowed.IsError)
        {
            return allowed.Errors;
        }

        // Update profile
        var changes = user.UpdateProfile(
            firstName: request.FirstName ?? string.Empty,
            lastName: request.LastName ?? string.Empty,
            phoneNumber: request.PhoneNumber,
            // Every account has a language and a time zone, and an update that leaves one out
            // keeps the person's own: neither column takes a null. The theme is theirs as well,
            // and administrators' updates omit it.
            preferredLanguage: request.PreferredLanguage ?? user.PreferredLanguage,
            timeZone: request.TimeZone ?? user.TimeZone,
            theme: request.Theme ?? user.Theme,
            modifiedBy: request.ModifiedBy);

        await _userRepository.UpdateAsync(user, cancellationToken);

        // The change is saved: a client that disconnects must not leave it unrecorded, nor the
        // person untold. A save that changed nothing is neither.
        if (changes.Count > 0)
        {
            await _publisher.Publish(
                new UserProfileUpdatedEvent(user.Id, changes, request.ModifiedBy), CancellationToken.None);
        }

        // Get user roles and permissions
        var roles = await _roleRepository.GetUserRolesAsync(user.Id, cancellationToken);
        var roleNames = roles.Select(r => r.Code).ToList();
        var permissions = await _permissionRepository.GetUserEffectivePermissionsAsync(user.Id, cancellationToken);

        _logger.LogInformation(
            "User updated: {UserId} by {ModifiedBy}",
            user.Id, request.ModifiedBy);

        return new UserDto
        {
            Id = user.Id,
            Email = user.Email,
            FirstName = user.FirstName,
            LastName = user.LastName,
            DisplayName = user.DisplayName,
            PhoneNumber = user.PhoneNumber,
            Status = user.Status,
            AccountType = user.ListedAs(holdsPlatformAuthority: permissions.Count > 0),
            EmailConfirmed = user.EmailConfirmed,
            PhoneConfirmed = user.PhoneConfirmed,
            TwoFactorEnabled = user.TwoFactorEnabled,
            PreferredLanguage = user.PreferredLanguage,
            TimeZone = user.TimeZone,
            Theme = user.Theme,
            LastLoginAt = user.LastLoginAt,
            CreatedAt = user.CreatedAt,
            ModifiedAt = user.ModifiedAt,
            Roles = roleNames,
            Permissions = permissions.ToList()
        };
    }
}
