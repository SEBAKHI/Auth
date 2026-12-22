using Auth.Application.Configuration;
using Auth.Domain.Constants;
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
/// account that cannot sign in, or one with a password or whose owner has signed in. Refuses a second
/// message within <see cref="Interval"/> too. Otherwise asks for it to be sent; the message's handler
/// sends it, and another records it.
/// </summary>
/// <remarks>
/// The interval is read from the delivery log, so the message sent when the account was added counts, and
/// one that never left (Dead) does not. Two limits, both accepted (OI-341): with <c>Notifications:UseOutbox</c>
/// off a message leaves no row there, so nothing holds the next one; and two requests at the same moment may
/// both find none.
/// </remarks>
public class SendWelcomeMessageCommandHandler : IRequestHandler<SendWelcomeMessageCommand, ErrorOr<Success>>
{
    /// <summary>The least time between two welcome messages to one account.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private readonly IUserRepository _userRepository;
    private readonly INotificationOutboxRepository _outbox;
    private readonly IPublisher _publisher;
    private readonly TimeProvider _time;
    private readonly EmailSettings _emailSettings;

    public SendWelcomeMessageCommandHandler(
        IUserRepository userRepository,
        INotificationOutboxRepository outbox,
        IPublisher publisher,
        TimeProvider time,
        IOptionsSnapshot<EmailSettings> emailSettings)
    {
        _userRepository = userRepository;
        _outbox = outbox;
        _publisher = publisher;
        _time = time;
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

        var since = _time.GetUtcNow().UtcDateTime - Interval;
        if (await _outbox.HasMessageSinceAsync(NotificationTypeCodes.AccountCreatedByAdmin, user.Id, since, cancellationToken))
        {
            return UserErrors.WelcomeSentRecently;
        }

        await _publisher.Publish(new WelcomeMessageRequestedEvent(user.Id, request.RequestedBy), CancellationToken.None);
        return Result.Success;
    }
}
