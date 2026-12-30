using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using ErrorOr;

namespace Auth.Application.Common;

/// <summary>
/// The mail of a code or a link that is stored already and stays the account's one live one (OI-346).
/// </summary>
public static class MailedSecretHandOver
{
    /// <summary>
    /// Hands the mail over. When it was not taken, by an answer or by an exception, nobody received the code or the
    /// link: it ends, so the next request makes a new one, and the answer or the exception goes on.
    /// </summary>
    /// <remarks>
    /// The ending is a step after the act that stored the row (<see cref="AfterCommit"/>): it gets no token a client
    /// can cancel, and when it fails as well, that is a line of its own and hides neither the answer nor the exception.
    /// </remarks>
    /// <param name="notifications">Where the mail goes.</param>
    /// <param name="mail">The mail, with the account it is for.</param>
    /// <param name="logger">The act's own logger.</param>
    /// <param name="end">Ends the account's code or link.</param>
    /// <param name="cancellationToken">Cancels the hand-over, and not the ending.</param>
    public static async Task<ErrorOr<Success>> SendOrEndAsync(
        this INotificationService notifications,
        NotificationRequest mail,
        ILogger logger,
        Func<CancellationToken, Task> end,
        CancellationToken cancellationToken)
    {
        var taken = false;
        try
        {
            var sent = await notifications.SendAsync(mail, cancellationToken);
            taken = !sent.IsError;
            return sent;
        }
        finally
        {
            if (!taken)
            {
                await AfterCommit.RunAsync(logger, mail.RecipientUserId, "end the code or the link that nobody received", () =>
                    end(CancellationToken.None));
            }
        }
    }
}
