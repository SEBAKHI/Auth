using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Application.Features.Users.CreateUsers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Options;

namespace Auth.Application.Features.Users.GetUserCreationOptions;

/// <summary>What the page that adds several people needs to know before it offers anything.</summary>
public sealed record GetUserCreationOptionsQuery : IRequest<ErrorOr<UserCreationOptions>>;

/// <summary>
/// Whether email sending is on, without which no account an administrator adds can sign in; the most
/// people each way takes; and whether a new account may be given authority over the platform, which it
/// cannot while two-step verification is required of platform administrators.
/// </summary>
public sealed record UserCreationOptions(bool EmailSending, int MostByHand, int MostWithWelcome, bool PlatformRolesAtCreation);

public class GetUserCreationOptionsQueryHandler : IRequestHandler<GetUserCreationOptionsQuery, ErrorOr<UserCreationOptions>>
{
    private readonly EmailSettings _emailSettings;
    private readonly IPlatformMfaPolicy _platformMfaPolicy;

    public GetUserCreationOptionsQueryHandler(IOptionsSnapshot<EmailSettings> emailSettings, IPlatformMfaPolicy platformMfaPolicy)
    {
        _emailSettings = emailSettings.Value;
        _platformMfaPolicy = platformMfaPolicy;
    }

    public Task<ErrorOr<UserCreationOptions>> Handle(GetUserCreationOptionsQuery request, CancellationToken cancellationToken) =>
        Task.FromResult<ErrorOr<UserCreationOptions>>(new UserCreationOptions(
            _emailSettings.Enabled, CreateUsersCommand.MostPeople, CreateUsersWithWelcomeCommand.MostPeople,
            PlatformRolesAtCreation: !_platformMfaPolicy.IsEnforcing));
}
