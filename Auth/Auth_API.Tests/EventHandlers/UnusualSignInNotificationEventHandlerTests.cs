using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth_API.Modules.Authentication.EventHandlers;
using Auth_API.Tests.Helpers;
using ErrorOr;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.EventHandlers;

/// <summary>
/// S25 PR C (AD7, AD8, AD11, C6): the unusual-sign-in email. Its variables are exactly the
/// type's catalogue, with one flag per reason; nothing is sent when the hour floor held the
/// email; the one link is the password-reset page; a fault never escapes and only its own
/// cancellation passes; and no line names the address, the country, the network or the email
/// address.
/// </summary>
/// <remarks>
/// Deliberate breaks, each seen red: send when the email is held; remove the catch; log the
/// country name in the failure line.
/// </remarks>
public class UnusualSignInNotificationEventHandlerTests
{
    private readonly Mock<INotificationService> _notifications = new();
    private readonly CapturingLogger<UnusualSignInNotificationEventHandler> _log = new();

    private static UnusualSignInDetectedEvent Notice(
        RiskSignals signals = RiskSignals.NewCountry | RiskSignals.NewNetwork,
        bool emailHeld = false,
        string? country = "Germany",
        string? network = "Example Telecom",
        string? device = "Chrome on Windows",
        string? address = "203.0.113.10") => new(
            Guid.NewGuid(), Guid.NewGuid(), signals, "owner@example.com", "Jane Doe", device, address, country, network,
            new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc), emailHeld, Guid.NewGuid(), DateTimeOffset.UtcNow);

    private UnusualSignInNotificationEventHandler Handler() => new(
        _notifications.Object,
        TestHelpers.CreateOptions(new EmailSettings { FrontendBaseUrl = "https://accounts.example.com/" }),
        _log);

    [Fact]
    public async Task SendsTheNotice_ToTheOwner_WithExactlyTheCataloguedVariables()
    {
        NotificationRequest? sent = null;
        _notifications
            .Setup(s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .Callback<NotificationRequest, CancellationToken>((request, _) => sent = request)
            .ReturnsAsync(Result.Success);
        var notice = Notice();

        await Handler().Handle(notice, CancellationToken.None);

        sent.Should().NotBeNull();
        sent!.TypeCode.Should().Be(NotificationTypeCodes.UnusualSignIn).And.Be("unusual-sign-in");
        sent.RecipientAddress.Should().Be("owner@example.com");
        sent.RecipientUserId.Should().Be(notice.UserId);
        sent.Variables.Keys.Should().BeEquivalentTo(UnusualSignInNotificationEventHandler.Variables);
        sent.Variables["NewCountry"].Should().Be(true);
        sent.Variables["NewDeviceOnNewNetwork"].Should().Be(false, "a new network alone is not a new device on it");
        sent.Variables["AfterFailures"].Should().Be(false);
        sent.Variables["Dormant"].Should().Be(false);
        sent.Variables["CountryName"].Should().Be("Germany");
        sent.Variables["NetworkName"].Should().Be("Example Telecom");
        sent.Variables["IpAddress"].Should().Be("203.0.113.10");
        sent.Variables["DeviceName"].Should().Be("Chrome on Windows");
        sent.Variables["SignedInAt"].Should().Be("2026-12-07 09:00:00Z");
        sent.Variables["SecureAccountLink"].Should().Be("https://accounts.example.com/forgot-password",
            "the ordinary reset page, never an action link (AD8)");
        _log.Entries.Should().BeEmpty();
    }

    [Theory]
    [InlineData(RiskSignals.NewDevice | RiskSignals.NewNetwork, "NewDeviceOnNewNetwork")]
    [InlineData(RiskSignals.AfterFailures, "AfterFailures")]
    [InlineData(RiskSignals.Dormant | RiskSignals.NewDevice, "Dormant")]
    public void EachReason_IsItsOwnFlag(RiskSignals signals, string reason)
    {
        var variables = UnusualSignInNotificationEventHandler.VariablesFor(Notice(signals), "https://example.com/forgot-password");

        foreach (var flag in new[] { "NewCountry", "NewDeviceOnNewNetwork", "AfterFailures", "Dormant" })
        {
            variables[flag].Should().Be(flag == reason, $"{flag} for {signals}");
        }
    }

    [Fact]
    public void UnknownNamesStayNull_AndAMissingAddressOrDeviceIsADash()
    {
        var variables = UnusualSignInNotificationEventHandler.VariablesFor(
            Notice(country: null, network: null, device: null, address: null), "https://example.com/forgot-password");

        variables["CountryName"].Should().BeNull("the template leaves the line out");
        variables["NetworkName"].Should().BeNull();
        variables["IpAddress"].Should().Be("—", "a dash reads the same in all seven languages");
        variables["DeviceName"].Should().Be("—");
    }

    [Fact]
    public async Task AHeldEmail_SendsNothing()
    {
        await Handler().Handle(Notice(emailHeld: true), CancellationToken.None);

        _notifications.Verify(s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Never,
            "one email per person per hour (ARR-0801)");
    }

    [Fact]
    public async Task AThrowingSender_DoesNotEscape_AndIsOneErrorLine_WithoutAPlace()
    {
        _notifications
            .Setup(s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("template store unavailable"));
        var notice = Notice();

        var act = () => Handler().Handle(notice, CancellationToken.None);

        await act.Should().NotThrowAsync();
        var line = _log.Entries.Should().ContainSingle().Subject;
        line.Level.Should().Be(LogLevel.Error);
        line.Values.Should().Contain(notice.UserId.ToString());
        AssertNoPlace(line);
    }

    [Fact]
    public async Task AFailedSend_IsOneErrorLine_WithoutAPlace()
    {
        _notifications
            .Setup(s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Error.NotFound("Template.NotFound", "No published template"));

        await Handler().Handle(Notice(), CancellationToken.None);

        AssertNoPlace(_log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Subject);
    }

    [Fact]
    public async Task ItsOwnCancellation_Passes()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        _notifications
            .Setup(s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException(cts.Token));

        var act = () => Handler().Handle(Notice(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _log.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task ACancellationNotOfItsOwnToken_IsCaughtLikeAnyFault()
    {
        _notifications
            .Setup(s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("smtp timed out"));

        var act = () => Handler().Handle(Notice(), CancellationToken.None);

        await act.Should().NotThrowAsync();
        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error);
    }

    private static void AssertNoPlace(CapturedLogEntry line)
    {
        // AD11: the account id only.
        var text = line.Message + " " + string.Join(" ", line.Values) + " " + line.Exception?.Message;
        text.Should().NotContainAny("Germany", "Example Telecom", "203.0.113.10", "owner@example.com", "Chrome on Windows");
    }
}
