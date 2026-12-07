using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using MediatR;
using Microsoft.Extensions.Options;

namespace Auth_API.Modules.Authentication.EventHandlers;

/// <summary>
/// Emails the account owner that a platform sign-in was unusual (S25, AD7, AD8), in place
/// of that sign-in's new-device email: what was unusual, where it came from (the country
/// and network the IP data names for the address, the address and the device), and the
/// ordinary password-reset page. Nothing when the hour floor held the email.
/// </summary>
/// <remarks>
/// <para>
/// No action link, for the reasons the new-device notice has none: a tokenized link in an
/// email is phishable on its own, and mail scanners prefetch links, so a link that ended
/// sessions would fire before anyone read the message. The one link is the
/// unauthenticated "change your password" page.
/// </para>
/// <para>
/// Best-effort: the sign-in is already recorded when this runs, and nothing it does may
/// reach the publisher. A failed send, and any fault before it, is one Error line and no
/// rethrow; only the cancellation of its own token passes (its publisher passes
/// <see cref="CancellationToken.None"/>). The email itself is at-least-once through the
/// notification outbox. No line names the address, the country, the network or the email
/// address (AD11): only the account id.
/// </para>
/// </remarks>
public sealed class UnusualSignInNotificationEventHandler : INotificationHandler<UnusualSignInDetectedEvent>
{
    /// <summary>
    /// Exactly the variables the <c>unusual-sign-in</c> type catalogues (seed 10), and that
    /// its seven templates may name (<c>UnusualSignInSeedContractTests</c>).
    /// </summary>
    public static readonly IReadOnlyList<string> Variables =
    [
        "UserName",
        "NewCountry",
        "NewDeviceOnNewNetwork",
        "AfterFailures",
        "Dormant",
        "CountryName",
        "NetworkName",
        "IpAddress",
        "DeviceName",
        "SignedInAt",
        "SecureAccountLink",
    ];

    private readonly INotificationService _notificationService;
    private readonly EmailSettings _emailSettings;
    private readonly ILogger<UnusualSignInNotificationEventHandler> _logger;

    public UnusualSignInNotificationEventHandler(
        INotificationService notificationService,
        IOptionsSnapshot<EmailSettings> emailSettings,
        ILogger<UnusualSignInNotificationEventHandler> logger)
    {
        _notificationService = notificationService;
        _emailSettings = emailSettings.Value;
        _logger = logger;
    }

    public async Task Handle(UnusualSignInDetectedEvent notification, CancellationToken cancellationToken)
    {
        if (notification.EmailHeld)
        {
            // One email per person per hour (ARR-0801): this one is recorded by the audit
            // row alone, and its sign-in's new-device email, if due, went instead.
            return;
        }

        try
        {
            await SendAsync(notification, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex,
                "Failed to arrange the unusual sign-in notice for user {UserId}", notification.UserId);
        }
    }

    /// <summary>
    /// The template's variables for one unusual sign-in. The reasons are one flag per leg of
    /// the notice rule (5-1), so the template says each in plain words; a name the IP data
    /// does not know stays null and its line is left out.
    /// </summary>
    public static Dictionary<string, object?> VariablesFor(UnusualSignInDetectedEvent notice, string secureAccountLink) =>
        new(StringComparer.Ordinal)
        {
            ["UserName"] = notice.DisplayName,
            ["NewCountry"] = notice.Signals.HasFlag(RiskSignals.NewCountry),
            ["NewDeviceOnNewNetwork"] = notice.Signals.HasFlag(RiskSignals.NewDevice | RiskSignals.NewNetwork),
            ["AfterFailures"] = notice.Signals.HasFlag(RiskSignals.AfterFailures),
            ["Dormant"] = notice.Signals.HasFlag(RiskSignals.Dormant),
            ["CountryName"] = notice.CountryName,
            ["NetworkName"] = notice.NetworkName,
            // An em dash rather than an empty string or a word: the template is
            // per-language, so an English "Unknown" would land inside an Arabic email.
            ["IpAddress"] = notice.IpAddress ?? "—",
            ["DeviceName"] = notice.DeviceName ?? "—",
            ["SignedInAt"] = notice.SignedInAt.ToString("u"),
            ["SecureAccountLink"] = secureAccountLink,
        };

    private async Task SendAsync(UnusualSignInDetectedEvent notification, CancellationToken cancellationToken)
    {
        var sendResult = await _notificationService.SendAsync(
            new NotificationRequest
            {
                TypeCode = NotificationTypeCodes.UnusualSignIn,
                RecipientAddress = notification.Email,
                RecipientName = notification.DisplayName,
                RecipientUserId = notification.UserId,
                Variables = VariablesFor(notification, _emailSettings.BuildFrontendUrl("/forgot-password"))
            },
            cancellationToken);

        if (sendResult.IsError)
        {
            _logger.LogError(
                "Failed to send the unusual sign-in notice to user {UserId}: {Error}",
                notification.UserId, sendResult.FirstError.Description);
        }
    }
}
