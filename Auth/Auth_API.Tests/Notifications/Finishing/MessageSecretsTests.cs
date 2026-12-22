using System.Text.RegularExpressions;
using Auth.Infrastructure.Notifications.Finishing;

namespace Auth_API.Tests.Notifications.Finishing;

/// <summary>What a template is given in place of a code or a link.</summary>
public class MessageSecretsTests
{
    private static Dictionary<string, object?> Values() => new(StringComparer.Ordinal)
    {
        ["UserName"] = "Jane",
        ["OtpCode"] = "482915",
        ["ResetLink"] = "https://accounts.example.com/reset?token=Vq3xK9",
    };

    [Fact]
    public void ACodeAndALink_AreReplacedByLettersOnly_AndNothingElseIs()
    {
        var secrets = new MessageSecrets(Values());

        secrets.Variables["UserName"].Should().Be("Jane");
        secrets.Variables["OtpCode"].Should().BeOfType<string>().Which.Should().MatchRegex("^[a-z]{28}$");
        secrets.Variables["ResetLink"].Should().BeOfType<string>().Which.Should().MatchRegex("^[a-z]{28}$");
        secrets.All.Select(secret => (secret.Name, secret.IsLink)).Should().Equal(("ResetLink", true), ("OtpCode", false));
    }

    [Fact]
    public void EveryRendering_HasMarkersOfItsOwn() =>
        Enumerable.Range(0, 50).Select(_ => new MessageSecrets(Values()).Variables["OtpCode"]).Should().OnlyHaveUniqueItems();

    /// <summary>A template may ask whether there is a link at all.</summary>
    [Fact]
    public void AnEmptyValue_StaysAsItWas()
    {
        var secrets = new MessageSecrets(new Dictionary<string, object?> { ["OtpCode"] = "", ["ResetLink"] = null });

        secrets.All.Should().BeEmpty();
        secrets.Variables.Should().BeEquivalentTo(new Dictionary<string, object?> { ["OtpCode"] = "", ["ResetLink"] = null });
        secrets.Fill("nothing to fill", value => value).Should().Be("nothing to fill");
        secrets.Find(secrets.Number("nothing to find")).Should().BeEmpty();
    }

    /// <summary>Sample data is an administrator's JSON, where a code can be a number.</summary>
    [Fact]
    public void AValueThatIsNotText_IsHiddenToo()
    {
        var secrets = new MessageSecrets(new Dictionary<string, object?> { ["OtpCode"] = 482915L });

        secrets.Fill($"Code {secrets.Variables["OtpCode"]}", value => value).Should().Be("Code 482915");
    }

    [Fact]
    public void EveryOccurrence_HasItsOwnNumber_AndItsPlace()
    {
        var secrets = new MessageSecrets(Values());
        var (code, link) = (secrets.Variables["OtpCode"], secrets.Variables["ResetLink"]);
        var text = $"{code}{code} <a href=\"{link}abcd\">{link}</a>";

        var numbered = secrets.Number(text);
        var found = secrets.Find(numbered).ToList();

        found.Select(at => at.Secret.Name).Should().Equal("OtpCode", "OtpCode", "ResetLink", "ResetLink");
        found.Select(at => at.Number).Should().OnlyHaveUniqueItems().And.OnlyContain(number => Regex.IsMatch(number, "^[a-z]{4}$"));
        found.Should().OnlyContain(at => numbered.Substring(at.From, at.To - at.From) == at.Secret.Marker + at.Number);
        secrets.WithoutNumbers(numbered).Should().Be(text, "letters that follow a marker are not its number");
    }

    [Fact]
    public void Fill_PutsEachValueInItsPlace_InTheEncodingAsked()
    {
        var secrets = new MessageSecrets(Values());

        secrets.Fill($"{secrets.Variables["OtpCode"]} at {secrets.Variables["ResetLink"]}", value => $"[{value}]")
            .Should().Be("[482915] at [https://accounts.example.com/reset?token=Vq3xK9]");
    }
}
