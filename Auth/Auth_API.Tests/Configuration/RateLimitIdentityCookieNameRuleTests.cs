using System.Text.Json;
using System.Text.RegularExpressions;
using Auth.Application.Configuration;
using Auth.Application.Features.SystemSettings.Common;
using Auth.Application.SystemSettings;
using Auth.Shared.RateLimiting;
using Auth_API.Tests.Infrastructure;
using ErrorOr;

namespace Auth_API.Tests.Configuration;

/// <summary>
/// Review of #231 (R2-4): the IdP session cookie never takes the rate-limit identity cookie's name, in any case. The
/// API reads cookie names ignoring case, so the two cookies would overwrite each other and no sign-in would last.
/// Refused at save, from the console, and at startup, from a file.
/// </summary>
/// <remarks>Deliberate break: compare the name ordinally in <c>IdentityProviderSettings.IsRateLimitIdentityCookieName</c>.</remarks>
public class RateLimitIdentityCookieNameRuleTests
{
    private static List<Error> Save(string name)
    {
        var errors = new List<Error>();
        SystemSettingsValueValidator.ValidateSectionRules(
            SystemSettingsRegistry.TryGet(IdentityProviderSettings.SectionName)!,
            [new KeyValuePair<string, JsonElement>(nameof(IdentityProviderSettings.IdpSessionCookieName), JsonSerializer.SerializeToElement(name))],
            errors,
            _ => null);
        return errors;
    }

    [Theory]
    [InlineData("auth_rl")]
    [InlineData("AUTH_RL")]
    [InlineData("Auth_Rl")]
    public void SavingTheIdentitysName_InAnyCase_IsRefused(string name)
    {
        var errors = Save(name);

        errors.Should().ContainSingle().Which.Code.Should().Be("SystemSettings.InvalidFieldValue");
        ((object[])errors[0].Metadata!["args"])[0].Should().Be(nameof(IdentityProviderSettings.IdpSessionCookieName));
    }

    [Theory]
    [InlineData("auth_idp")]
    [InlineData("auth_rl2")]
    public void SavingAnotherName_IsAccepted(string name) => Save(name).Should().BeEmpty();

    [Fact]
    public void TheRulesName_IsTheIdentityCookiesOwn() =>
        IdentityProviderSettings.RateLimitIdentityCookieName.Should().Be(RateLimitIdentity.CookieName,
            "the settings layer, which does not reference Auth.Shared, holds the same name");

    [Fact]
    public void TheApi_RefusesTheName_AtStartup()
    {
        var program = File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_API", "Program.cs")).Replace("\r\n", "\n");

        program.Should().MatchRegex(new Regex(
            @"builder\.Services\.AddOptions<IdentityProviderSettings>\(\)\s*\.Validate\(\s*settings => !IdentityProviderSettings\.IsRateLimitIdentityCookieName\(settings\.IdpSessionCookieName\),[^;]*?\)\s*\.ValidateOnStart\(\);"),
            "the API fails to start with the name in a file, as the console refuses it at save");
    }
}
