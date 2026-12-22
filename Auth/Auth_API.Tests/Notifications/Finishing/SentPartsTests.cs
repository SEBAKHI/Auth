using System.Net;
using System.Net.Sockets;
using System.Text;
using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
using Auth.Domain.Enums;
using Auth.Infrastructure.Notifications.Channels;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Notifications.Finishing;

/// <summary>What leaves for the mail server, and what the log says of it.</summary>
public class SentPartsTests
{
    /// <summary>A message whose design had to be left out goes as text alone. An empty HTML part would be shown in its place, and hide the code.</summary>
    [Theory]
    [InlineData("", false)]
    [InlineData("<p>482915</p>", true)]
    public async Task AMessageHasAnHtmlPart_OnlyWhenItHasAnHtmlBody(string html, bool hasPart)
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var receive = ReceiveAsync(server);
        var settings = SettingsFor(server);

        var isSent = await new SmtpEmailSender(settings, Mock.Of<ILogger<SmtpEmailSender>>())
            .SendAsync("sign-in", "jane@example.com", "Hello", html, "482915", CancellationToken.None);

        isSent.Should().BeTrue();
        var message = await receive.WaitAsync(TimeSpan.FromSeconds(30));
        message.Should().Contain("Content-Type: text/plain").And.Contain("482915");
        message.Contains("Content-Type: text/html", StringComparison.Ordinal).Should().Be(hasPart);
    }

    /// <summary>A code can stand in a subject, so the log names the message by its type: sent, not sent, or with mail turned off.</summary>
    [Theory]
    [InlineData(true, true, "sign-in", "Email sent successfully to j**e@example.com: sign-in")]
    [InlineData(true, false, "sign-in", "Failed to send email to j**e@example.com: sign-in")]
    [InlineData(false, false, "sign-in", "Email sending disabled. Would have sent to j**e@example.com [en]: sign-in")]
    [InlineData(false, false, null, "Email sending disabled. Would have sent to j**e@example.com [en]: template-test")]
    public async Task TheLog_NamesTheType_AndNeverTheSubject(bool isEnabled, bool hasServer, string? typeCode, string line)
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var receive = hasServer ? ReceiveAsync(server) : Task.FromResult(string.Empty);
        var settings = SettingsFor(server, isEnabled);
        if (!hasServer)
        {
            server.Stop();
        }

        var senderLog = new CapturingLogger<SmtpEmailSender>();
        var channelLog = new CapturingLogger<EmailNotificationChannel>();

        await new EmailNotificationChannel(settings, new SmtpEmailSender(settings, senderLog), Mock.Of<IEnvironmentInfo>(), channelLog).SendAsync(
            new RenderedNotification
            {
                Channel = NotificationChannelType.Email,
                RecipientAddress = "jane@example.com",
                NotificationTypeCode = typeCode,
                LanguageCode = "en",
                Subject = "482915 is your code",
                BodyHtml = "<p>482915</p>",
                BodyText = "482915",
            },
            CancellationToken.None);

        await receive.WaitAsync(TimeSpan.FromSeconds(30));
        var entry = senderLog.Entries.Concat(channelLog.Entries).Should().ContainSingle().Subject;
        entry.Message.Should().Be(line);
        entry.Values.Should().NotContain(value => value.Contains("482915", StringComparison.Ordinal));
    }

    private static Microsoft.Extensions.Options.IOptionsMonitor<EmailSettings> SettingsFor(TcpListener server, bool isEnabled = true) =>
        TestHelpers.CreateOptions(new EmailSettings
        {
            Enabled = isEnabled,
            SmtpHost = "127.0.0.1",
            SmtpPort = ((IPEndPoint)server.LocalEndpoint).Port,
            UseSsl = false,
            SenderEmail = "noreply@example.com",
        });

    /// <summary>As much of a mail server as one message needs.</summary>
    private static async Task<string> ReceiveAsync(TcpListener server)
    {
        using var client = await server.AcceptTcpClientAsync();
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII);
        await using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
        var message = new StringBuilder();
        await writer.WriteLineAsync("220 test");
        while (await reader.ReadLineAsync() is { } command && !command.StartsWith("QUIT", StringComparison.Ordinal))
        {
            if (command != "DATA")
            {
                await writer.WriteLineAsync("250 test");
                continue;
            }

            await writer.WriteLineAsync("354 test");
            while (await reader.ReadLineAsync() is { } line && line != ".")
            {
                message.AppendLine(line);
            }

            await writer.WriteLineAsync("250 test");
        }

        await writer.WriteLineAsync("221 test");
        return message.ToString();
    }
}
