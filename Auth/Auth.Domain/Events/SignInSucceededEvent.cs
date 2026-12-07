using Auth.Domain.Enums;
using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// A platform sign-in (no application id) has succeeded and its rows are written: the
/// session, the account's last sign-in, the attempt row and the device ledger. Published
/// once per sign-in, after those rows, so that what reacts to it can never delay or undo
/// them (S25, AD10). Its handler compares the sign-in with the account's history and then
/// decides the sign-in's notice: the new-device email, or under <c>Risk:Mode = Notify</c>
/// the unusual-sign-in email in its place (AD7).
/// </summary>
/// <remarks>
/// <para>
/// Carries only what its readers need to compare the sign-in with the account's history
/// and to tell its owner, without asking the request again: in-process, never persisted,
/// not a wire contract. It carries the client address because the comparison derives the
/// country and network from it in memory; no handler may write that address, anything
/// derived from it, or the email address, to a log line or an audit row (AD11).
/// </para>
/// <para>
/// Exactly one handler: the builder publishes the new-device notice itself only when this
/// hand-over throws, which with one handler that never throws means nothing was decided
/// (<c>UnusualSignInNoticeTests</c>).
/// </para>
/// <para>
/// The prior sign-in is carried as its two values, <see cref="PriorSignInKnown"/> and
/// <see cref="PriorLastLoginUtc"/>: whether the statement that recorded this sign-in
/// answered, and the time it replaced. Unknown is never read as "never".
/// </para>
/// </remarks>
/// <param name="EventId">Generated once, when the event is created.</param>
/// <param name="UserId">The account that signed in.</param>
/// <param name="Email">The account's address: the notice's recipient.</param>
/// <param name="DisplayName">The name the notice greets the owner by.</param>
/// <param name="Novelty">What the device ledger answered for this sign-in's browser.</param>
/// <param name="AlertEligible">
/// Whether the device ledger found this sign-in's new-device notice due (alerts on, a new
/// device, the account signed in before, outside the per-person floor). The stamp that
/// makes it so is already written: the notice goes out once, from the handler.
/// </param>
/// <param name="DeviceName">The browser and system as the notice names them; null when unrecognised.</param>
/// <param name="IpAddress">The client address the sign-in was recorded with, as the caller passed it.</param>
/// <param name="Provenance">
/// Where that address came from: <see cref="ClientAddressProvenance.Gateway"/> only when the
/// request's gateway-stated address is the one the caller passed.
/// </param>
/// <param name="SignInAt">The sign-in's own instant (UTC): its auth_time, the device stamp and the floor's clock.</param>
/// <param name="SessionId">The session this sign-in created, never counted as the account's earlier activity.</param>
/// <param name="CurrentAttemptId">
/// The attempt row this sign-in wrote or settled, never counted as its own history; null
/// when no open ceremony row was found to settle.
/// </param>
/// <param name="PriorSignInKnown">Whether the statement that recorded this sign-in reported the previous one.</param>
/// <param name="PriorLastLoginUtc">The previous sign-in's time; null when there was none, or when it is unknown.</param>
/// <param name="AccountCreatedAt">When the account was created: the start of its activity when it never signed in.</param>
/// <param name="TriggeredBy">The account the sign-in proved.</param>
/// <param name="OccurredAt">When the sign-in happened: the same instant as <paramref name="SignInAt"/>.</param>
public sealed record SignInSucceededEvent(
    Guid EventId,
    Guid UserId,
    string Email,
    string DisplayName,
    DeviceNovelty Novelty,
    bool AlertEligible,
    string? DeviceName,
    string? IpAddress,
    ClientAddressProvenance Provenance,
    DateTime SignInAt,
    Guid SessionId,
    Guid? CurrentAttemptId,
    bool PriorSignInKnown,
    DateTime? PriorLastLoginUtc,
    DateTime AccountCreatedAt,
    Guid? TriggeredBy,
    DateTimeOffset OccurredAt) : IDomainEvent
{
    /// <summary>
    /// What <c>ToString()</c> prints: the ids only. The record carries the email address and
    /// the client address, which no log line may hold (AD11), even through an event written
    /// whole by mistake.
    /// </summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("EventId = ").Append(EventId).Append(", UserId = ").Append(UserId);
        return true;
    }
}
