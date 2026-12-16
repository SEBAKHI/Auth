using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using API_Gateway.Configuration;
using API_Gateway.RateLimiting;
using Auth.Application.Configuration;
using Auth.Domain.Entities;
using Auth.Infrastructure.Authentication;
using Auth_API.Controllers;
using Auth_API.Tests.Authentication.OidcUserInfo;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// OI-326 PR C, T-G5: the settings pull carries how the API verifies a platform token. The API sends
/// the issuer, audience and clock skew its scheme was built with, never the live setting, and the
/// public half of the keys it accepts now. The gateway keeps the last usable values, holds none when
/// the API accepts none, and with none counts every bucket on the network, as before.
/// </summary>
public sealed class GatewaySettingsChannelTests : IDisposable
{
    private static readonly string[] PrivateMembers = ["d", "p", "q", "dp", "dq", "qi"];

    private readonly UserInfoTokens _tokens = new();
    private readonly UserInfoTokens _second = new();
    private readonly User _user = TestHelpers.CreateUser();

    public void Dispose()
    {
        _tokens.Dispose();
        _second.Dispose();
    }

    #region The API's half

    [Fact]
    public void TheApi_SendsTheValuesItsSchemeWasBuiltWith_NeverTheLiveSetting()
    {
        var live = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "https://saved-not-restarted.example.org",
            ["Jwt:Audience"] = "saved-not-restarted",
            ["Jwt:ClockSkewSeconds"] = "5",
        }).Build();

        var sent = GatewayChannel.ApiResponse(_tokens.Settings, _tokens.SigningKeys, live).PlatformTokens;

        sent.Issuer.Should().Be(UserInfoTokens.Issuer, "issuer, audience and skew are restart-required: the API validates with its startup values");
        sent.Audience.Should().Be(_tokens.Settings.Audience);
        sent.ClockSkew.Should().Be(_tokens.Settings.ClockSkew);
    }

    [Fact]
    public void TheApi_SendsTheKeysItAcceptsNow_ThePublicHalfAlone()
    {
        var json = GatewayChannel.ApiAnswer(_tokens.Settings, _tokens.SigningKeys);

        using var document = JsonDocument.Parse(json);
        Members(document.RootElement).Should().NotContain(PrivateMembers, "no private parameter of a key ever travels");
        var keys = document.RootElement.GetProperty("platformTokens").GetProperty("keys");
        using var jwks = JsonDocument.Parse(_tokens.Service.GetJwks());
        var published = jwks.RootElement.GetProperty("keys")[0];
        keys.GetArrayLength().Should().Be(1);
        keys[0].GetProperty("kid").GetString().Should().Be(published.GetProperty("kid").GetString());
        keys[0].GetProperty("n").GetString().Should().Be(published.GetProperty("n").GetString(), "the modulus the JWKS publishes");
        keys[0].GetProperty("e").GetString().Should().Be(published.GetProperty("e").GetString());
        keys[0].EnumerateObject().Select(member => member.Name).Should().BeEquivalentTo(["kid", "n", "e"]);
    }

    #endregion

    #region The gateway's half

    [Fact]
    public async Task WithNoKeys_EveryBucketCountsTheNetwork_AsBefore_AndNoneLeavesARequestToTheGlobalBucket()
    {
        var gateway = new GatewayChannel();
        await NoKeysAsync(gateway, "before the first pull");

        // A pull from an API older than this gateway, after one that sent keys: an API rolled back
        // verifies no one here, and must not leave keys it may since retire (F7 review, finding 2).
        await gateway.PullAsync(GatewayChannel.ApiAnswer(_tokens.Settings, _tokens.SigningKeys));
        (await gateway.CallerAsync("GET", "/api/v1/Auth/me", _tokens.ForPlatform(_user))).Person.Should().Be(_user.Id.ToString());
        await gateway.PullAsync(WithoutPlatformSection(GatewayChannel.ApiAnswer(_tokens.Settings, _tokens.SigningKeys)));
        await NoKeysAsync(gateway, "an older API sends no keys");

        // A pull from an API that accepts no key, after one that sent some.
        await gateway.PullAsync(GatewayChannel.ApiAnswer(_tokens.Settings, _tokens.SigningKeys));
        (await gateway.CallerAsync("GET", "/api/v1/Auth/me", _tokens.ForPlatform(_user))).Person.Should().Be(_user.Id.ToString());
        await gateway.PullAsync(GatewayChannel.ApiAnswer(_tokens.Settings, new SignerKeys()));
        await NoKeysAsync(gateway, "an empty key set leaves none");
    }

    [Fact]
    public async Task APullThatDropsAKey_StopsCountingItsTokens_OnTheirHolder()
    {
        var gateway = new GatewayChannel();
        await gateway.PullAsync(GatewayChannel.ApiAnswer(_tokens.Settings, new SignerKeys(_tokens.SigningKeys, _second.SigningKeys)));
        (await gateway.CallerAsync("GET", "/api/v1/Auth/me", _tokens.ForPlatform(_user))).Person.Should().Be(_user.Id.ToString());
        (await gateway.CallerAsync("GET", "/api/v1/Auth/me", _second.ForPlatform(_user))).Person.Should().Be(_user.Id.ToString());

        await gateway.PullAsync(GatewayChannel.ApiAnswer(_tokens.Settings, new SignerKeys(_second.SigningKeys)));

        (await gateway.CallerAsync("GET", "/api/v1/Auth/me", _tokens.ForPlatform(_user))).Should().Be(new GatewayCaller(HoldsKeys: true, Person: null),
            "the API no longer accepts that key");
        (await gateway.CallerAsync("GET", "/api/v1/Auth/me", _second.ForPlatform(_user))).Person.Should().Be(_user.Id.ToString());
    }

    /// <summary>
    /// Review rounds 1 and 2 (R2-7, R3-1): three keys of distinct kids, the token's signer first, in the
    /// middle or last. A token with no kid, or a kid no key carries, is tried against every key, so a
    /// resolver that tries one end of the list alone, or any fixed place in it, counts it on the network.
    /// </summary>
    [Theory]
    [InlineData(null, 0)]
    [InlineData(null, 1)]
    [InlineData(null, 2)]
    [InlineData("a-kid-no-key-carries", 0)]
    [InlineData("a-kid-no-key-carries", 1)]
    [InlineData("a-kid-no-key-carries", 2)]
    public async Task WithThreeKeysOfDistinctKids_ATokenWithNoKidOrAnUnknownOne_IsTriedAgainstEvery_WhereverItsSignerStands(
        string? kid, int signerAt)
    {
        using var other = TestSigningKeys.Service(Signer("other-key"));
        using var another = TestSigningKeys.Service(Signer("another-key"));
        var signers = new List<ISigningKeyMaterial> { other.SigningKeys, another.SigningKeys };
        signers.Insert(signerAt, _tokens.SigningKeys);
        var kids = new List<string> { "other-key", "another-key" };
        kids.Insert(signerAt, _tokens.Key.KeyId);

        var gateway = new GatewayChannel();
        await gateway.PullAsync(GatewayChannel.ApiAnswer(_tokens.Settings, new SignerKeys([.. signers])));
        gateway.Settings.Current.PlatformTokens!.Keys.Select(key => key.KeyId).Should().Equal(kids,
            "three keys of distinct kids, the token's signer at place {0}", signerAt);

        var token = _tokens.Custom(_user.Id, descriptor =>
        {
            descriptor.Audience = _tokens.Settings.Audience;
            descriptor.SigningCredentials = new SigningCredentials(
                new RsaSecurityKey(((RsaSecurityKey)_tokens.Key).Rsa) { KeyId = kid }, SecurityAlgorithms.RsaSha256);
        });
        (await UserInfoTokens.ValidateAsync(token, AccessTokenValidationFor(new SignerKeys([.. signers]))))
            .IsValid.Should().BeTrue("the API tries every key it accepts when none carries the token's kid");

        (await gateway.CallerAsync("GET", "/api/v1/Auth/me", token)).Person.Should().Be(_user.Id.ToString(),
            "every accepted key is tried, wherever the signer stands");
    }

    private JwtSettings Signer(string keyId) => new()
    {
        Issuer = UserInfoTokens.Issuer,
        Audience = _tokens.Settings.Audience,
        KeyId = keyId,
        PrivateKeyPem = TestSigningKeys.NewPrivateKeyPem(),
    };

    [Fact]
    public async Task TheLog_SaysWhyTheKeysAreGone_AnOlderApi_OrAnEmptyKeySet()
    {
        const string olderApi = "The Auth API sends no platform keys; is it older than this gateway?";
        const string noKey = "The Auth API accepts no platform key now";
        var gateway = new GatewayChannel();

        await gateway.PullAsync(GatewayChannel.ApiAnswer(_tokens.Settings, _tokens.SigningKeys));
        await gateway.PullAsync(WithoutPlatformSection(GatewayChannel.ApiAnswer(_tokens.Settings, _tokens.SigningKeys)));
        gateway.Logs.Entries.Should().ContainSingle(entry => entry.Message.StartsWith(olderApi, StringComparison.Ordinal));
        gateway.Logs.Entries.Should().NotContain(entry => entry.Message.StartsWith(noKey, StringComparison.Ordinal));

        await gateway.PullAsync(GatewayChannel.ApiAnswer(_tokens.Settings, _tokens.SigningKeys));
        await gateway.PullAsync(GatewayChannel.ApiAnswer(_tokens.Settings, new SignerKeys()));
        gateway.Logs.Entries.Should().ContainSingle(entry => entry.Message.StartsWith(noKey, StringComparison.Ordinal));
        gateway.Logs.Entries.Should().ContainSingle(entry => entry.Message.StartsWith(olderApi, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, "The Auth API sends no platform keys; is it older than this gateway?")]
    [InlineData(false, "The Auth API accepts no platform key now")]
    public async Task TheFirstPull_SaysWhyThereAreNoKeys_OnceAcrossPulls(bool olderApi, string line)
    {
        var gateway = new GatewayChannel();
        var answer = olderApi
            ? WithoutPlatformSection(GatewayChannel.ApiAnswer(_tokens.Settings, _tokens.SigningKeys))
            : GatewayChannel.ApiAnswer(_tokens.Settings, new SignerKeys());

        await gateway.PullAsync(answer);
        await gateway.PullAsync(answer);

        gateway.Settings.Current.PlatformTokens.Should().BeNull();
        gateway.Logs.Entries.Should().ContainSingle(entry => entry.Message.StartsWith(line, StringComparison.Ordinal),
            "the seed holds no keys, so the first pull says why there are none, and the second changes nothing");
    }

    [Fact]
    public async Task AFailedPull_KeepsTheLastValues()
    {
        var gateway = new GatewayChannel();
        await gateway.PullAsync(GatewayChannel.ApiAnswer(_tokens.Settings, _tokens.SigningKeys));
        var held = gateway.Settings.Current.PlatformTokens;

        await gateway.FailedPullAsync();

        gateway.Settings.Current.PlatformTokens.Should().BeSameAs(held);
        (await gateway.CallerAsync("GET", "/api/v1/Auth/me", _tokens.ForPlatform(_user))).Person.Should().Be(_user.Id.ToString());
    }

    [Theory]
    [InlineData("issuer", null)]
    [InlineData("audience", "  ")]
    [InlineData("clockSkew", "-00:00:01")]
    [InlineData("n", "not base64url!")]
    [InlineData("kid", "")]
    public async Task AnUnusableSection_KeepsTheLastValues(string member, string? value)
    {
        var gateway = new GatewayChannel();
        await gateway.PullAsync(GatewayChannel.ApiAnswer(_tokens.Settings, _tokens.SigningKeys));
        var held = gateway.Settings.Current.PlatformTokens;

        await gateway.PullAsync(WithCorsOrigin(WithMember(GatewayChannel.ApiAnswer(_tokens.Settings, new SignerKeys(_second.SigningKeys)), member, value)));

        gateway.Settings.Current.PlatformTokens.Should().BeSameAs(held, "a section with {0} = {1} is not applied", member, value ?? "null");
        gateway.Settings.Current.CorsAllowedOrigins.Should().Equal(["https://changed.example.org"],
            "the rest of the same pull is applied: the section was rejected, the pull did not fail");
    }

    /// <summary>
    /// Review round 2 (R2-3, row 482 (b)): held keys live one poll interval and the API's five minutes past
    /// the last pull that confirmed them. The first failed pull past that drops them, with one warning; CORS
    /// and the limits keep their last values; a pull that brings keys restores them.
    /// </summary>
    [Fact]
    public async Task HeldKeys_GoAtTheFirstFailedPullPastTheirLifetime_WithOneWarning_AndAPullBringsThemBack()
    {
        const string dropped = "No pull has confirmed the Auth API's platform keys";
        var gateway = new GatewayChannel();
        gateway.Clock.Advance(TimeSpan.Zero);
        var answer = GatewayChannel.ApiAnswer(_tokens.Settings, _tokens.SigningKeys);
        await gateway.PullAsync(answer);
        var held = gateway.Settings.Current;
        held.PlatformTokens.Should().NotBeNull();
        var lifetime = GatewayChannel.PollInterval + GatewayRuntimeSettingsPoller.ApiKeyReuse;

        gateway.Clock.Advance(lifetime - TimeSpan.FromSeconds(1));
        await gateway.FailedPullAsync();
        gateway.Settings.Current.Should().BeSameAs(held, "a second before the end of their lifetime, the keys stay");

        gateway.Clock.Advance(TimeSpan.FromSeconds(2));
        await gateway.FailedPullAsync();
        gateway.Settings.Current.Should().Be(held with { PlatformTokens = null },
            "a second past it, the first failed pull drops the keys, and CORS and the limits keep their last values");
        await NoKeysAsync(gateway, "the keys are past their lifetime");

        gateway.Clock.Advance(GatewayChannel.PollInterval);
        await gateway.FailedPullAsync();
        gateway.Logs.Entries.Where(entry => entry.Message.StartsWith(dropped, StringComparison.Ordinal))
            .Should().ContainSingle("one warning per outage").Which.Level.Should().Be(LogLevel.Warning);

        await gateway.PullAsync(answer);
        gateway.Settings.Current.PlatformTokens.Should().NotBeNull("a pull that brings keys restores them");
        (await gateway.CallerAsync("GET", "/api/v1/Auth/me", _tokens.ForPlatform(_user))).Person
            .Should().Be(_user.Id.ToString(), "a person counts on their own buckets again");
    }

    /// <summary>
    /// R2-3: a pull whose key section is rejected confirms nothing. Past their lifetime the held keys go as
    /// after a failed pull, while the rest of that pull is applied.
    /// </summary>
    [Fact]
    public async Task ARejectedSection_ConfirmsNothing_SoPastTheirLifetimeTheHeldKeysGo()
    {
        var gateway = new GatewayChannel();
        gateway.Clock.Advance(TimeSpan.Zero);
        await gateway.PullAsync(GatewayChannel.ApiAnswer(_tokens.Settings, _tokens.SigningKeys));
        var rejected = WithCorsOrigin(WithMember(GatewayChannel.ApiAnswer(_tokens.Settings, _tokens.SigningKeys), "n", "not base64url!"));

        gateway.Clock.Advance(GatewayChannel.PollInterval + GatewayRuntimeSettingsPoller.ApiKeyReuse);
        await gateway.PullAsync(rejected);
        gateway.Settings.Current.PlatformTokens.Should().NotBeNull("at the very end of their lifetime the keys still stand");

        gateway.Clock.Advance(TimeSpan.FromSeconds(1));
        await gateway.PullAsync(rejected);
        await NoKeysAsync(gateway, "only rejected sections came for longer than the keys' lifetime");
        gateway.Settings.Current.CorsAllowedOrigins.Should().Equal(["https://changed.example.org"], "the rest of that pull is applied");
    }

    /// <summary>R2-3: the gateway holds the API's keys no longer than the API lets any relying party reuse them.</summary>
    [Fact]
    public void TheHeldKeysLifetime_IsTheReuseTheApiAllowsItsKeys()
    {
        var maxAge = Regex.Match(DiscoveryController.JwksCacheControl, @"\bmax-age=(\d+)\b");
        maxAge.Success.Should().BeTrue(DiscoveryController.JwksCacheControl);
        GatewayRuntimeSettingsPoller.ApiKeyReuse.Should().Be(
            TimeSpan.FromSeconds(int.Parse(maxAge.Groups[1].Value, CultureInfo.InvariantCulture)));
    }

    private async Task NoKeysAsync(GatewayChannel gateway, string because)
    {
        gateway.Settings.Current.PlatformTokens.Should().BeNull(because);
        var caller = await gateway.CallerAsync("GET", "/api/v1/Auth/me", _tokens.ForPlatform(_user));
        caller.Should().Be(default(GatewayCaller), because);
        caller.LeftToTheGlobalBucket.Should().BeFalse("Q4 applies only while the gateway holds keys ({0})", because);
        caller.LeavesAuthToTheGlobalBucket(new Microsoft.AspNetCore.Http.DefaultHttpContext { Request = { Path = "/api/v1/Auth/login" } }.Request)
            .Should().BeFalse(because);
    }

    #endregion

    private TokenValidationParameters AccessTokenValidationFor(ISigningKeyMaterial keys) =>
        Auth_API.Common.Authentication.AccessTokenValidation.Platform(_tokens.Settings, keys);

    private static IEnumerable<string> Members(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().SelectMany(member => Members(member.Value).Prepend(member.Name)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Members),
        _ => [],
    };

    private static string WithoutPlatformSection(string json)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        node.Remove("platformTokens").Should().BeTrue();
        return node.ToJsonString();
    }

    private static string WithCorsOrigin(string json)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        node["corsAllowedOrigins"] = new System.Text.Json.Nodes.JsonArray("https://changed.example.org");
        return node.ToJsonString();
    }

    private static string WithMember(string json, string member, string? value)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        var section = node["platformTokens"]!.AsObject();
        var target = member is "n" or "kid" ? section["keys"]![0]!.AsObject() : section;
        target[member] = value;
        return node.ToJsonString();
    }
}
