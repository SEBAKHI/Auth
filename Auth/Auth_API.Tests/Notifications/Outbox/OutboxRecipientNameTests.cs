using Auth.Domain.Entities;
using Auth.Domain.Enums;

namespace Auth_API.Tests.Notifications.Outbox;

/// <summary>
/// REVIEW 211 F9 (pre-existing): a recipient name longer than the delivery log's column
/// (NVARCHAR(200)) failed the outbox insert, so every email to that account failed, security
/// notices included. An account's name can reach 201 characters (first and last name, 100
/// each, and a space), and an account without one is named by its address. The message keeps
/// at most 200 characters, never half of a surrogate pair.
/// </summary>
/// <remarks>Deliberate break: remove the cap; the long cases go red.</remarks>
public class OutboxRecipientNameTests
{
    private static NotificationOutboxMessage Message(string? recipientName) => NotificationOutboxMessage.Create(
        "unusual-sign-in", NotificationChannelType.Email, null, "owner@example.com", recipientName, Guid.NewGuid(), "en",
        null, null, null, "Subject", "<p>Body</p>", null, null);

    [Fact]
    public void ANameOfFirstAndLastNameAtTheirLimits_FitsTheColumn()
    {
        var name = new string('a', 100) + " " + new string('b', 100);

        Message(name).RecipientName.Should().HaveLength(NotificationOutboxMessage.RecipientNameMaxLength).And.HaveLength(200)
            .And.Be(name[..200]);
    }

    [Fact]
    public void ANameThatFits_IsUnchanged()
    {
        var name = new string('a', 200);

        Message(name).RecipientName.Should().Be(name);
        Message(null).RecipientName.Should().BeNull();
    }

    [Fact]
    public void ACutNeverEndsOnHalfASurrogatePair()
    {
        // 199 characters, then a character outside the basic plane (two UTF-16 units).
        var name = new string('a', 199) + char.ConvertFromUtf32(0x1F600) + "tail";

        var kept = Message(name).RecipientName!;

        kept.Should().HaveLength(199);
        char.IsHighSurrogate(kept[^1]).Should().BeFalse();
    }
}
