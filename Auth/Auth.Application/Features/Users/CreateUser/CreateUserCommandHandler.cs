using Auth.Application.Common;
using Auth.Application.Features.Users.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using Auth.Application.DTOs;
using Auth.Domain.Errors;
using Auth.Application.Validators;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.CreateUser;

/// <summary>
/// Handler for creating a new user.
/// </summary>
public class CreateUserCommandHandler : IRequestHandler<CreateUserCommand, ErrorOr<UserDto>>
{
    private readonly IPermissionRepository _permissionRepository;
    private readonly NewAccountPassword _password;
    private readonly NewAccountWriter _writer;

    public CreateUserCommandHandler(
        IPermissionRepository permissionRepository,
        NewAccountPassword password,
        NewAccountWriter writer)
    {
        _permissionRepository = permissionRepository;
        _password = password;
        _writer = writer;
    }

    public async Task<ErrorOr<UserDto>> Handle(CreateUserCommand request, CancellationToken cancellationToken)
    {
        // Before the password is hashed: a taken address costs nothing.
        var free = await _writer.EnsureAddressFreeAsync(request.Email, cancellationToken);
        if (free.IsError)
        {
            return free.Errors;
        }

        var passwordHash = await _password.HashAsync(request.Password, nameof(request.Password), cancellationToken);
        if (passwordHash.IsError)
        {
            return passwordHash.Errors;
        }

        // Create user
        var user = User.Create(
            email: request.Email,
            passwordHash: passwordHash.Value,
            firstName: request.FirstName,
            lastName: request.LastName,
            createdBy: request.CreatedBy,
            phoneNumber: request.PhoneNumber,
            preferredLanguage: request.PreferredLanguage ?? "en",
            timeZone: request.TimeZone ?? "UTC",
            theme: request.Theme ?? "system",
            mustChangePassword: request.RequirePasswordChange,
            accountType: request.AccountType);

        var written = await _writer.WriteAsync(user, cancellationToken);
        if (written.IsError)
        {
            return written.Errors;
        }

        // Get effective permissions for the user
        var permissions = await _permissionRepository.GetUserEffectivePermissionsAsync(user.Id, cancellationToken);

        return new UserDto
        {
            Id = user.Id,
            Email = user.Email,
            FirstName = user.FirstName,
            LastName = user.LastName,
            DisplayName = user.DisplayName,
            PhoneNumber = user.PhoneNumber,
            Status = user.Status,
            EmailConfirmed = user.EmailConfirmed,
            PhoneConfirmed = user.PhoneConfirmed,
            TwoFactorEnabled = user.TwoFactorEnabled,
            MustChangePassword = user.MustChangePassword,
            AccountType = user.AccountType,
            PreferredLanguage = user.PreferredLanguage,
            TimeZone = user.TimeZone,
            Theme = user.Theme,
            LastLoginAt = user.LastLoginAt,
            CreatedAt = user.CreatedAt,
            ModifiedAt = user.ModifiedAt,
            // OI-109: an account is created with no role. Roles are granted only
            // through POST api/v1/users/{id}/roles, which runs PermissionGrantGuard
            // and PlatformGrantFactorGuard; users:create alone grants no authority.
            Roles = [],
            Permissions = permissions.ToList()
        };
    }
}
