using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Auth.Application.Notifications;
using Auth.Domain.Errors;
using ErrorOr;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Notifications.Finishing;

/// <summary>
/// OI-342: every form of <see cref="MessageForms"/>, published, rolled back to, and sent after it was published
/// before the check existed.
/// </summary>
public class MessageFormsTests
{
    private const string OtherCode = "730164";
    private const string OtherLink = "https://accounts.example.com/reset?token=Zt8pB6nRs4";

    public static TheoryData<string> Refused => new(MessageForms.Refused.Keys);
    public static TheoryData<string> Accepted => new(MessageForms.Accepted.Keys);

    [Fact]
    public void TheTables_HoldEveryForm()
    {
        MessageForms.Refused.Should().HaveCount(156);
        MessageForms.Accepted.Should().HaveCount(55);
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task Publish_Refuses(string form) => IsRefused(await new MessageKit().PublishAsync(MessageForms.Refused[form]));

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task Rollback_Refuses(string form) => IsRefused(await new MessageKit().RollbackAsync(MessageForms.Refused[form]));

    [Theory]
    [MemberData(nameof(Accepted))]
    public async Task PublishAndRollback_Accept(string form)
    {
        (await new MessageKit().PublishAsync(MessageForms.Accepted[form])).IsError.Should().BeFalse();
        (await new MessageKit().RollbackAsync(MessageForms.Accepted[form])).IsError.Should().BeFalse();
    }

    /// <summary>Character by character what the template makes of the values themselves.</summary>
    [Theory]
    [MemberData(nameof(Accepted))]
    public async Task Send_LeavesAnAcceptedMessageAsItIs(string form)
    {
        var body = MessageForms.Accepted[form];
        var kit = new MessageKit();

        var sent = await kit.SendAsync(body);

        var expected = Regex.Replace(body, @"\{% (?:if OtpCode|endif) %\}", string.Empty);
        foreach (var (name, value) in MessageKit.Values())
        {
            expected = expected.Replace($"{{{{{name}}}}}", HtmlEncoder.Default.Encode((string)value!));
        }

        sent.BodyHtml.Should().Be($"<html><body>{expected}</body></html>");
        kit.Log.Entries.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task Send_DeliversTheValues_InTheirPlaceOnly_AndLogsOneLineWithoutThem(string form)
    {
        var body = MessageForms.Refused[form];
        var kit = new MessageKit();

        var sent = await kit.SendAsync(body);

        Shows(sent).Should().BeTrue("a code or a link always arrives");
        var line = kit.Log.Entries.Should().ContainSingle().Which;
        line.Level.Should().Be(LogLevel.Error);
        line.Message.Should().StartWith("notification.foreign-link-removed: type sign-in, template version 7, at ");
        line.Message.Should().NotContain(MessageKit.Code).And.NotContain("Vq3xK9dLw2").And.NotContain("Jane");

        // In a tag, a value is only ever the start of a link's address.
        foreach (var tag in Regex.Matches(sent.BodyHtml, "<[^>]*>").Select(match => match.Value).Where(tag => Holds(tag, MessageKit.Code) || Holds(tag, MessageKit.ResetLink)))
        {
            tag.Should().Contain($"href=\"{HtmlEncoder.Default.Encode(MessageKit.ResetLink)}").And.NotContain(MessageKit.Code);
        }

        // Another person's message differs from this one in the values, and in nothing else.
        var other = await new MessageKit().SendAsync(body, values: MessageKit.Values(OtherCode, OtherLink));
        AsTemplate(sent.BodyHtml, MessageKit.Code, MessageKit.ResetLink).Should().Be(AsTemplate(other.BodyHtml, OtherCode, OtherLink));
        AsTemplate(sent.BodyText, MessageKit.Code, MessageKit.ResetLink).Should().Be(AsTemplate(other.BodyText, OtherCode, OtherLink));

        // And what was sent is a message that could be published.
        if (sent.BodyHtml.Length > 0)
        {
            var again = await new MessageKit().PublishAsync(AsTemplate(sent.BodyHtml, MessageKit.Code, MessageKit.ResetLink));
            again.IsError.Should().BeFalse(again.IsError ? again.FirstError.Description + sent.BodyHtml : "");
        }
    }

    private static bool Shows(RenderedNotification sent)
    {
        var text = sent.BodyHtml.Length > 0 ? sent.BodyHtml : sent.BodyText;
        return Holds(text, MessageKit.Code) || Holds(text, MessageKit.ResetLink);
    }

    private static bool Holds(string text, string value) =>
        text.Contains(value, StringComparison.Ordinal) || text.Contains(HtmlEncoder.Default.Encode(value), StringComparison.Ordinal);

    private static string AsTemplate(string text, string code, string link) => text
        .Replace(HtmlEncoder.Default.Encode(link), "{{ResetLink}}")
        .Replace(link, "{{ResetLink}}")
        .Replace(code, "{{OtpCode}}");

    private static void IsRefused(ErrorOr<Success> result)
    {
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(NotificationErrors.UnsafeContent("en", "x", "").Code);
        var args = result.FirstError.Metadata!["args"].Should().BeOfType<object[]>().Which;
        args.Should().HaveCount(3).And.NotContain(MessageKit.Code);
        args[0].Should().Be("en");
        args[2].Should().BeOneOf("-", "other.example", "auth.example.com");
    }
}
