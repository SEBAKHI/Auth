using Auth.Domain.Enums;
using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// A platform sign-in was unusual under the notice rule (5-1) while <c>Risk:Mode</c> was
/// <c>Notify</c> (S25, AD7): a new country, refused passwords before it, a dormant account,
/// or a new device on a new network. Raised once per such sign-in, after its comparison,
/// by the comparison's handler; never for an application's code exchange, and never under
/// <c>Monitor</c>. Nothing is refused: the sign-in is already complete.
/// </summary>
/// <remarks>
/// <para>
/// Two readers: the owner's email, sent in place of that sign-in's new-device email, and
/// the audit row. When <see cref="EmailHeld"/> is true the hour floor held the email (one
/// per person per hour, ARR-0801): the audit row is still written, and the new-device
/// email goes out if it was due.
/// </para>
/// <para>
/// The address, the country, the network, the device and the email address exist here
/// only to be written into the rendered email (AD11). No handler may write any of them to
/// a log line or an audit row: the audit row carries the signals alone.
/// </para>
/// </remarks>
/// <param name="EventId">Generated once, when the event is created.</param>
/// <param name="UserId">The account that signed in.</param>
/// <param name="Signals">The signals found, the unusual ones among them.</param>
/// <param name="Email">The account's address: the email's recipient.</param>
/// <param name="DisplayName">The name the email greets the owner by.</param>
/// <param name="DeviceName">The browser and system; null when unrecognised.</param>
/// <param name="IpAddress">The address the sign-in was recorded with; null when unavailable.</param>
/// <param name="CountryName">The address's country as the IP data names it (English); null when unknown.</param>
/// <param name="NetworkName">The address's network (autonomous system) as the IP data names it; null when unknown.</param>
/// <param name="SignedInAt">The sign-in's own instant (UTC).</param>
/// <param name="EmailHeld">Whether the hour floor held the email: the audit row only.</param>
/// <param name="TriggeredBy">The account the sign-in proved.</param>
/// <param name="OccurredAt">When the sign-in was found unusual.</param>
public sealed record UnusualSignInDetectedEvent(
    Guid EventId,
    Guid UserId,
    RiskSignals Signals,
    string Email,
    string DisplayName,
    string? DeviceName,
    string? IpAddress,
    string? CountryName,
    string? NetworkName,
    DateTime SignedInAt,
    bool EmailHeld,
    Guid? TriggeredBy,
    DateTimeOffset OccurredAt) : IDomainEvent
{
    /// <summary>
    /// What <c>ToString()</c> prints: the ids only. The record carries the email address,
    /// the client address, the country and the network, none of which may reach a log line
    /// (AD11), even through an event written whole by mistake.
    /// </summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("EventId = ").Append(EventId).Append(", UserId = ").Append(UserId);
        return true;
    }
}
