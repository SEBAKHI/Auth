using Auth.Application.Features.Authentication.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Domain.ValueObjects;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// OI-318: the ticket of a sign-in held for a new password says what that sign-in was, for fifteen minutes,
/// and nothing about it can be changed on the way.
/// </summary>
/// <remarks>Deliberate break, verified red: the ticket's time not compared.</remarks>
public sealed class PasswordChangeTicketTests
{
    private static readonly DateTime IssuedAt = new(2026, 12, 25, 9, 14, 30, DateTimeKind.Utc);
    private static readonly DateTime ChangedAt = new DateTime(2026, 12, 20, 8, 3, 11).AddTicks(1234567);

    private readonly ICredentialHasher _keys = TestCredentialHashers.SingleKey();

    private static PasswordChangeTicket Ticket(bool staySignedIn = true, bool passwordEverChanged = true, bool hasARow = true) => new(
        Guid.NewGuid(), passwordEverChanged ? ChangedAt : null,
        AuthenticationMethods.EmailCode.With(AuthenticationMethods.Totp), staySignedIn, hasARow ? Guid.NewGuid() : null, IssuedAt);

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void ItReadsWhatItWasIssuedWith(bool staySignedIn, bool passwordEverChanged, bool hasARow)
    {
        var ticket = Ticket(staySignedIn, passwordEverChanged, hasARow);

        PasswordChangeTicket.Read(ticket.Sign(_keys), _keys, IssuedAt).Should().Be(ticket);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(15 * 60, true)]
    [InlineData(15 * 60 + 1, false)]
    [InlineData(-1, false)]
    public void ItAnswersForFifteenMinutes_AndNeverBeforeItsTime(int secondsLater, bool answers)
    {
        var text = Ticket().Sign(_keys);

        (PasswordChangeTicket.Read(text, _keys, IssuedAt.AddSeconds(secondsLater)) is not null).Should().Be(answers);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void ItRefusesAnyFieldChanged(int field)
    {
        var fields = Ticket().Sign(_keys).Split('|');
        fields.Should().HaveCount(7, "every field is tried below");
        fields[field] = (fields[field][0] == '1' ? '2' : '1') + fields[field][1..];

        PasswordChangeTicket.Read(string.Join('|', fields), _keys, IssuedAt).Should().BeNull();
    }

    /// <summary>
    /// On a ring that never rotated, where every purpose signs with the same key: the label inside what is
    /// signed is what tells them apart.
    /// </summary>
    [Fact]
    public void ItRefusesTheSameTextSignedForAnythingElse()
    {
        var text = Ticket().Sign(_keys);
        var signed = text[..text.LastIndexOf('|')];

        foreach (var purpose in Enum.GetValues<CredentialPurpose>())
        {
            PasswordChangeTicket.Read($"{signed}|{_keys.Hash(purpose, signed)}", _keys, IssuedAt)
                .Should().BeNull($"{purpose} is another credential");
        }
    }

    [Theory]
    [InlineData("not a ticket")]
    [InlineData("||||||")]
    [InlineData("1|2|3|4|5|6|7")]
    [InlineData("1|2|3|4|5|6|7|8|9")]
    public void ItRefusesTextThatIsNoTicket(string text)
    {
        PasswordChangeTicket.Read(text, _keys, IssuedAt).Should().BeNull();
    }
}
