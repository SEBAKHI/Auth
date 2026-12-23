using System.Reflection;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Auth.Infrastructure;

/// <summary>
/// Publishes an event to its handlers one after another, each on its own (OI-341): a handler that throws
/// leaves one Error line, the handlers after it still run, and the act that published the event succeeds.
/// </summary>
/// <remarks>
/// <para>
/// Events are published after the act is saved, so a failure here cannot undo it. Passed on, it would
/// tell the person that a saved act failed, and keep the later handlers from recording it or writing to
/// its owner. One place for the rule, so a handler added without a <c>catch</c> of its own keeps it too.
/// </para>
/// <para>
/// The line's own words name the handler's type, the event's type and every id the event carries (its
/// <see cref="Guid"/> properties, by name), so it says which account, role or key it is about. Nothing else
/// of the event is written: some carry an address, a link or a code. The exception is logged with it as
/// everywhere else, its text included.
/// </para>
/// <para>
/// One failure is passed on: a cancellation, when the token given to the publish is cancelled, since
/// whoever published has then asked for the rest to stop.
/// </para>
/// <para>
/// Not covered: a handler the container cannot build fails before any handler is called, and that
/// exception still reaches the publisher of the event.
/// </para>
/// </remarks>
public sealed class IsolatingNotificationPublisher : INotificationPublisher
{
    private readonly ILogger<IsolatingNotificationPublisher> _logger;

    public IsolatingNotificationPublisher(ILogger<IsolatingNotificationPublisher> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task Publish(
        IEnumerable<NotificationHandlerExecutor> handlerExecutors,
        INotification notification,
        CancellationToken cancellationToken)
    {
        foreach (var handler in handlerExecutors)
        {
            try
            {
                await handler.HandlerCallback(notification, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(
                    ex,
                    "{Handler} failed on {Event} ({EventIds}). What happened before the event stands; what this handler does for it did not happen.",
                    handler.HandlerInstance.GetType().Name,
                    notification.GetType().Name,
                    IdsOf(notification));
            }
        }
    }

    /// <summary>The event's ids, chosen by their type alone: a text can never be among them.</summary>
    private static string IdsOf(INotification notification) =>
        string.Join(", ", notification.GetType()
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.PropertyType == typeof(Guid) || property.PropertyType == typeof(Guid?))
            .Select(property => $"{property.Name}: {property.GetValue(notification) ?? "none"}"));
}
