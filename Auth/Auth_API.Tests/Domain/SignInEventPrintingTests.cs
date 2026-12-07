using Auth.Domain.Enums;
using Auth.Domain.Events;

namespace Auth_API.Tests.Domain;

/// <summary>
/// S25 PR C, REVIEW 211 F5 (AD11): the three sign-in notice events carry the email address,
/// the client address, the country and the network. A record's generated <c>ToString()</c>
/// prints every member, so an event written whole to a log line would leak them; each prints
/// its ids only.
/// </summary>
/// <remarks>Deliberate break: delete one <c>PrintMembers</c> override; its case goes red.</remarks>
public class SignInEventPrintingTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly DateTime At = new(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc);

    public static TheoryData<string, object> Events => new()
    {
        {
            nameof(UnusualSignInDetectedEvent),
            new UnusualSignInDetectedEvent(
                Guid.NewGuid(), UserId, RiskSignals.NewCountry, "owner@example.com", "Jane Doe", "Chrome on Windows",
                "203.0.113.10", "Germany", "Example Telecom", At, EmailHeld: false, UserId, new DateTimeOffset(At))
        },
        {
            nameof(SignInSucceededEvent),
            new SignInSucceededEvent(
                Guid.NewGuid(), UserId, "owner@example.com", "Jane Doe", DeviceNovelty.New, AlertEligible: true,
                "Chrome on Windows", "203.0.113.10", ClientAddressProvenance.Gateway, At, Guid.NewGuid(), Guid.NewGuid(),
                PriorSignInKnown: true, At.AddDays(-3), At.AddYears(-1), UserId, new DateTimeOffset(At))
        },
        {
            nameof(NewDeviceSignInEvent),
            new NewDeviceSignInEvent(UserId, "owner@example.com", "Jane Doe", "Chrome on Windows", "203.0.113.10", At)
        },
    };

    [Theory]
    [MemberData(nameof(Events))]
    public void ToString_PrintsTheIdsOnly(string name, object notice)
    {
        var text = notice.ToString();

        text.Should().Contain(UserId.ToString(), $"{name} still names its account");
        text.Should().NotContainAny("owner@example.com", "203.0.113.10", "Germany", "Example Telecom", "Jane Doe", "Chrome on Windows");
    }
}
