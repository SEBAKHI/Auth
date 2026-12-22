using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Constants;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;
using Microsoft.Extensions.Options;

namespace Auth_API.Modules.UserManagement.EventHandlers;

/// <summary>
/// Sends the welcome message (<see cref="NotificationTypeCodes.AccountCreatedByAdmin"/>) to an account
/// an administrator added without a password: it is ready, and the person signs in with a code sent to
/// the address. To an address nobody has confirmed yet, unlike the other notices, since that is what
/// the message is for; it carries no secret, and the code it points to goes to the same address.
/// </summary>
/// <remarks>Best-effort: the account is saved, and a failure here is logged, never rethrown.</remarks>
public class WelcomeMessageNotificationEventHandler : INotificationHandler<WelcomeMessageRequestedEvent>
{
    /// <summary>The variables the template is given, each of them every time.</summary>
    public static readonly IReadOnlyList<string> Variables = ["UserName", "SignInLink", "ManageSecurityLink"];

    private readonly IUserRepository _userRepository;
    private readonly INotificationService _notificationService;
    private readonly EmailSettings _emailSettings;
    private readonly ILogger<WelcomeMessageNotificationEventHandler> _logger;

    public WelcomeMessageNotificationEventHandler(
        IUserRepository userRepository,
        INotificationService notificationService,
        IOptionsSnapshot<EmailSettings> emailSettings,
        ILogger<WelcomeMessageNotificationEventHandler> logger)
    {
        _userRepository = userRepository;
        _notificationService = notificationService;
        _emailSettings = emailSettings.Value;
        _logger = logger;
    }

    public async Task Handle(WelcomeMessageRequestedEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            if (await _userRepository.GetByIdAsync(notification.UserId, cancellationToken) is not { } user)
            {
                return;
            }

            var sent = await _notificationService.SendAsync(
                new NotificationRequest
                {
                    TypeCode = NotificationTypeCodes.AccountCreatedByAdmin,
                    RecipientAddress = user.Email.Value,
                    RecipientName = user.NameToShow,
                    RecipientUserId = user.Id,
                    LanguageCode = user.PreferredLanguage,
                    TriggeredBy = notification.RequestedBy,
                    Variables = new Dictionary<string, object?>
                    {
                        ["UserName"] = user.NameToShow,
                        ["SignInLink"] = _emailSettings.BuildFrontendUrl("/login"),
                        ["ManageSecurityLink"] = _emailSettings.BuildFrontendUrl("/profile?tab=security")
                    }
                },
                cancellationToken);

            if (sent.IsError)
            {
                _logger.LogError(
                    "Failed to send the welcome message to user {UserId}: {Error}",
                    notification.UserId, sent.FirstError.Description);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Failed to send the welcome message to user {UserId}", notification.UserId);
        }
    }
}
