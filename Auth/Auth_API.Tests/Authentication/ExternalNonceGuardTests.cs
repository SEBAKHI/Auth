using System.Reflection;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Common;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// Unit tests for <see cref="ExternalNonceGuard"/> — the rule that a provider
/// sign-in's nonce must be one this server issued to this browser.
/// </summary>
/// <remarks>
/// The property under test is narrow and worth stating exactly: the guard does
/// not check the token. It establishes only that the presented value came from
/// this server and reached this browser. Comparing it to the token's own claim
/// is the provider's job, and neither check is worth anything without the other
/// — which is what made the previous arrangement hollow, since a caller supplied
/// both sides of the only comparison being made.
/// </remarks>
public class ExternalNonceGuardTests
{
    private const string Address = "203.0.113.7";
    private const string Agent = "Mozilla/5.0 (Test)";

    private readonly CapturingLogger<ExternalNonceGuard> _logger = new();

    private ExternalNonceGuard Guard() => TestHelpers.CreateExternalNonceGuard(logger: _logger);

    // The stand-in hasher in TestHelpers.
    private static string CookieFor(string nonce) => $"hash:{nonce}";

    private static ExternalNonceAttempt Attempt(string? nonce, string? cookie, string? userAgent = Agent)
        => new("google", nonce, cookie, Address, userAgent);

    [Fact]
    public void Validate_MatchingPair_Succeeds_AndLogsNothing()
    {
        var result = Guard().Validate(Attempt("nonce-abc", CookieFor("nonce-abc")));

        result.IsError.Should().BeFalse();
        _logger.Entries.Should().BeEmpty("an accepted nonce is the ordinary sign-in, not evidence of anything");
    }

    [Fact]
    public void Validate_NonceFromAnotherBrowser_IsRejected()
    {
        // The replay this exists to stop. The attacker holds a token minted for
        // the victim's browser, so its nonce is the victim's; the cookie in the
        // attacker's browser vouches for a different one. Sending either value
        // fails one of the two comparisons.
        var result = Guard().Validate(Attempt("victims-nonce", CookieFor("attackers-nonce")));

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("ExternalAuth.NonceRequired");
    }

    [Theory]
    [InlineData(null, "hash:something")]
    [InlineData("", "hash:something")]
    [InlineData("nonce-abc", null)]
    [InlineData("nonce-abc", "")]
    public void Validate_MissingEitherHalf_IsRejected(string? nonce, string? cookie)
    {
        // One half alone proves nothing, so neither is optional. A caller who
        // simply omits the cookie must not be waved through.
        var result = Guard().Validate(Attempt(nonce, cookie));

        result.IsError.Should().BeTrue();
    }

    /// <summary>
    /// S10 T-1: every refusal writes ONE Warning, from the guard, naming why and from
    /// where, so a replay attempt can be told apart from a broken client. The address
    /// and agent are in the rendered message, because the log file writes that alone.
    /// </summary>
    [Theory]
    [InlineData(null, "hash:anything", "MissingNonce")]
    [InlineData("nonce-abc", null, "MissingCookie")]
    [InlineData("victims-nonce", "hash:attackers-nonce", "Mismatch")]
    public void Validate_Failure_LogsOneWarningWithReasonAddressAndAgent(string? nonce, string? cookie, string reason)
    {
        var result = Guard().Validate(Attempt(nonce, cookie));

        result.FirstError.Code.Should().Be("ExternalAuth.NonceRequired");
        _logger.Entries.Should().ContainSingle();
        var entry = _logger.Entries[0];
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Message.Should().Contain("provider google")
            .And.Contain($"reason {reason}")
            .And.Contain($"client {Address}")
            .And.Contain($"agent {Agent}");
    }

    [Fact]
    public void Validate_Failure_NeverLogsTheNonceOrTheCookie()
    {
        Guard().Validate(Attempt("secret-nonce-value", "hash:other-secret"));

        var entry = _logger.Entries.Should().ContainSingle().Subject;
        entry.Message.Should().NotContain("secret-nonce-value").And.NotContain("other-secret");
        entry.Values.Should().NotContain(value => value.Contains("secret"));
    }

    /// <summary>
    /// The user agent is whatever the caller sends. A line break in it would write a
    /// second, forged line into the log file; a megabyte of it would flood the file.
    /// </summary>
    [Fact]
    public void Validate_UserAgentWithLineBreak_IsCutAndCleaned()
    {
        var forged = "Agent/1.0\r\n[WRN] Forged line\u2028and more\u0000" + new string('x', 500);

        Guard().Validate(Attempt(null, null, forged));

        var entry = _logger.Entries.Should().ContainSingle().Subject;
        entry.Message.Should().NotContainAny("\r", "\n", "\u2028", "\u0000");
        entry.Message.Should().Contain("agent Agent/1.0  [WRN] Forged line and more ");
        var logged = entry.Message[(entry.Message.IndexOf("agent ", StringComparison.Ordinal) + "agent ".Length)..^1];
        logged.Length.Should().Be(ExternalNonceGuard.MaxLoggedUserAgentLength);
    }

    /// <summary>
    /// A right-to-left override or an isolate would make a viewer that honours them show the
    /// rest of the line reversed, and a lone surrogate half is not text. A whole pair is kept
    /// (review of PR 212).
    /// </summary>
    [Fact]
    public void Validate_AgentWithBidiOverride_IsCleaned()
    {
        var forged = "Agent/1.0 \u202Eexe.txt \u2066isolated\u2069 \u200Bzero \uD800lone \uDE00low \uD83D\uDE00pair";

        Guard().Validate(Attempt(null, null, forged));

        var entry = _logger.Entries.Should().ContainSingle().Subject;
        entry.Message.Should().NotContainAny("\u202E", "\u2066", "\u2069", "\u200B");
        entry.Message.Should().Contain("agent Agent/1.0  exe.txt  isolated   zero  lone  low \uD83D\uDE00pair");
    }

    /// <summary>
    /// Without the gateway, the address is the first forwarded entry as the caller sent it:
    /// it is cut and cleaned like the agent (review of PR 212).
    /// </summary>
    [Fact]
    public void Validate_ForwardedAddress_IsCutAndCleaned()
    {
        var forged = "203.0.113.9\n[WRN] forged" + new string('9', 500);

        Guard().Validate(new ExternalNonceAttempt("google", null, null, forged, Agent));

        var entry = _logger.Entries.Should().ContainSingle().Subject;
        entry.Message.Should().NotContain("\n");
        entry.Message.Should().Contain("client 203.0.113.9 [WRN] forged");
        var start = entry.Message.IndexOf("client ", StringComparison.Ordinal) + "client ".Length;
        var end = entry.Message.IndexOf(", agent ", start, StringComparison.Ordinal);
        (end - start).Should().Be(ExternalNonceGuard.MaxLoggedAddressLength);
    }

    [Fact]
    public void Validate_RejectionSaysNothingAboutWhichHalfFailed()
    {
        // Absent, mismatched and never-issued all answer identically, so probing
        // cannot distinguish "this browser holds no cookie" from "that nonce is
        // not the one it holds". Only the log says which.
        var guard = Guard();

        var missing = guard.Validate(Attempt(null, null));
        var noCookie = guard.Validate(Attempt("nonce-abc", null));
        var mismatched = guard.Validate(Attempt("nonce-abc", CookieFor("different")));

        missing.FirstError.Should().Be(mismatched.FirstError);
        noCookie.FirstError.Should().Be(mismatched.FirstError);
    }

    /// <summary>
    /// S10 T-10: no setting can turn the guard off. A switch one console click flips
    /// would reopen the replay for every account at once; the guard reads nothing
    /// from configuration, and the settings class has no such member.
    /// </summary>
    [Fact]
    public void ExternalNonceGuard_HasNoSettingsDependency()
    {
        var constructorParameters = typeof(ExternalNonceGuard)
            .GetConstructors()
            .SelectMany(constructor => constructor.GetParameters())
            .Select(parameter => parameter.ParameterType)
            .ToList();
        constructorParameters.Should().NotBeEmpty("the reflection must have found the constructor");
        constructorParameters.Should().NotContain(type => ReadsConfiguration(type));

        var fields = typeof(ExternalNonceGuard)
            .GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Select(field => field.FieldType)
            .ToList();
        fields.Should().NotBeEmpty("the reflection must have found the guard's fields");
        fields.Should().NotContain(type => ReadsConfiguration(type));

        typeof(ExternalAuthSettings).GetMember("RequireNonce").Should().BeEmpty();
    }

    /// <summary>
    /// A way to read a setting: the settings class itself, any wrapper of it
    /// (<c>IOptions</c>, <c>IOptionsMonitor</c>, <c>IOptionsSnapshot</c>), or raw configuration.
    /// </summary>
    private static bool ReadsConfiguration(Type type) =>
        type == typeof(ExternalAuthSettings)
        || typeof(Microsoft.Extensions.Configuration.IConfiguration).IsAssignableFrom(type)
        || (type.IsGenericType && type.GetGenericArguments().Any(ReadsConfiguration));
}
