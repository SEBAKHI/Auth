using System.Globalization;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.ValueObjects;

namespace Auth.Application.Features.Authentication.Common;

/// <summary>
/// What a sign-in held for a new password hands back (OI-318): enough to complete that sign-in once the
/// person has chosen one, and nothing that opens anything before.
/// </summary>
/// <remarks>
/// <para>
/// The wire format is
/// <c>{unixSeconds}|{userId}|{changedTicks}|{methods}|{staySignedIn}|{attemptId}|{signature}</c>. The
/// signature covers everything before it, under the keyring's own purpose for it, and a label no other
/// caller writes: until the first rotation of the platform key every purpose signs with the same one, and
/// the label is what keeps this ticket apart.
/// </para>
/// <para>
/// It works once with no table behind it: the new password moves the time it holds. That time is compared
/// here, tick by tick, and never sent to SQL, where a parameter is rounded.
/// </para>
/// </remarks>
/// <param name="UserId">The account that signed in.</param>
/// <param name="PasswordChangedAt">When the account's password was last changed, as that sign-in read it.</param>
/// <param name="Methods">What that sign-in proved.</param>
/// <param name="StaySignedIn">The person's "Stay signed in" choice, as they made it.</param>
/// <param name="AttemptId">
/// The sign-in's row in the history, which its end settles: one sign-in, one row. Null when it has none.
/// </param>
/// <param name="IssuedAt">When it was issued, in UTC, to the second.</param>
public sealed record PasswordChangeTicket(
    Guid UserId,
    DateTime? PasswordChangedAt,
    AuthenticationMethods Methods,
    bool StaySignedIn,
    Guid? AttemptId,
    DateTime IssuedAt)
{
    /// <summary>How long a ticket answers: fixed, long enough to choose a password and save it.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private const string Label = "password-change-ticket:v1:";
    private const char Separator = '|';
    private const int SignedFields = 6;
    private const string Yes = "1";
    private const string No = "0";

    /// <summary>The ticket of a sign-in to <paramref name="user"/>, as the sign-in read the account.</summary>
    public static PasswordChangeTicket For(
        User user, AuthenticationMethods methods, bool staySignedIn, Guid? attemptId, DateTime nowUtc) =>
        new(user.Id, user.PasswordChangedAt, methods, staySignedIn, attemptId, nowUtc);

    /// <summary>
    /// Whether <paramref name="user"/> is still the account this ticket was issued for: it owes a new
    /// password, and its password is the one that sign-in read.
    /// </summary>
    public bool StillAnswersFor(User user) =>
        user.OwesNewPassword && user.PasswordChangedAt == PasswordChangedAt;

    /// <summary>The ticket as the person's page carries it.</summary>
    public string Sign(ICredentialHasher credentialHasher)
    {
        var signed = string.Join(
            Separator,
            new DateTimeOffset(IssuedAt, TimeSpan.Zero).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            UserId.ToString("N"),
            PasswordChangedAt?.Ticks.ToString(CultureInfo.InvariantCulture),
            Methods.Value.ToString(CultureInfo.InvariantCulture),
            StaySignedIn ? Yes : No,
            AttemptId?.ToString("N"));

        return $"{signed}{Separator}{credentialHasher.Hash(CredentialPurpose.PasswordChangeTicket, Label + signed)}";
    }

    /// <summary>
    /// The ticket <paramref name="text"/> carries, or null when it is none of ours, has been changed, or is
    /// older than <see cref="Lifetime"/>.
    /// </summary>
    public static PasswordChangeTicket? Read(string text, ICredentialHasher credentialHasher, DateTime nowUtc)
    {
        // Only a text whose signature verifies is worth reading.
        var fields = text.Split(Separator, SignedFields + 1);
        if (fields.Length != SignedFields + 1
            || !credentialHasher.Verify(
                CredentialPurpose.PasswordChangeTicket, Label + string.Join(Separator, fields[..SignedFields]), fields[SignedFields]))
        {
            return null;
        }

        var ticket = new PasswordChangeTicket(
            Guid.ParseExact(fields[1], "N"),
            fields[2].Length == 0 ? null : new DateTime(long.Parse(fields[2], CultureInfo.InvariantCulture)),
            AuthenticationMethods.FromStored(int.Parse(fields[3], CultureInfo.InvariantCulture)),
            fields[4] == Yes,
            fields[5].Length == 0 ? null : Guid.ParseExact(fields[5], "N"),
            DateTimeOffset.FromUnixTimeSeconds(long.Parse(fields[0], CultureInfo.InvariantCulture)).UtcDateTime);

        // One from the future is a clock problem or a forgery with a leaked key.
        return ticket.IssuedAt > nowUtc || nowUtc - ticket.IssuedAt > Lifetime ? null : ticket;
    }
}
