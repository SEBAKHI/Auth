using Auth.Application.Configuration;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Options;

namespace Auth.Application.Features.Users.SendWelcomeMessage;

/// <summary>
/// Refuses where the message would lead to a refusal or say what is not so: email sending off, an
/// account that cannot sign in, or one with a password or whose owner has signed in. Otherwise asks for
/// it to be sent; the message's handler sends it, and another records it.
/// </summary>
public class SendWelcomeMessageCommandHandler : IRequestHandler<SendWelcomeMessageCommand, ErrorOr<Success>>
{
    private readonly IUserRepository _userRepository;
    private readonly IPublisher _publisher;
    private readonly EmailSettings _emailSettings;

    public SendWelcomeMessageCommandHandler(
        IUserRepository userRepository,
        IPublisher publisher,
        IOptionsSnapshot<EmailSettings> emailSettings)
    {
        _userRepository = userRepository;
        _publisher = publisher;
        _emailSettings = emailSettings.Value;
    }

    public async Task<ErrorOr<Success>> Handle(SendWelcomeMessageCommand request, CancellationToken cancellationToken)
    {
        if (!_emailSettings.Enabled)
        {
            return UserErrors.SignInNeedsEmailSending;
        }

        var user = await _userRepository.GetByIdAsync(request.UserId, cancellationToken);
        if (user is null)
        {
            return UserErrors.NotFound(request.UserId);
        }

        if (user.Status != UserStatus.Active)
        {
            return UserErrors.WelcomeNeedsActiveAccount;
        }

        // Its words are for a person added without a password, who has not come yet.
        if (user.PasswordHash is not null || user.LastLoginAt is not null)
        {
            return UserErrors.WelcomeNotAwaited;
        }

        await _publisher.Publish(new WelcomeMessageRequestedEvent(user.Id, request.RequestedBy), CancellationToken.None);
        return Result.Success;
    }
}
