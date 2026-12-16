using System.Security.Cryptography;
using System.Text.Json;
using API_Gateway.Configuration;
using API_Gateway.RateLimiting;
using Auth.Application.Configuration;
using Auth.Domain.Entities;
using Auth.Infrastructure.Authentication;
using Auth_API.Tests.Authentication.OidcUserInfo;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Configuration;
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

    [Theory]
    [InlineData(null)]
    [InlineData("a-kid-neither-key-carries")]
    public async Task WithTwoKeysOfDistinctKids_ATokenWithNoKidOrAnUnknownOne_IsTriedAgainstEvery_TheSignerListedSecond(string? kid)
    {
        using var first = TestSigningKeys.Service(new JwtSettings
        {
            Issuer = UserInfoTokens.Issuer,
            Audience = _tokens.Settings.Audience,
            KeyId = "first-key",
            PrivateKeyPem = TestSigningKeys.NewPrivateKeyPem(),
        });
        var gateway = new GatewayChannel();
        await gateway.PullAsync(GatewayChannel.ApiAnswer(_tokens.Settings, new SignerKeys(first.SigningKeys, _tokens.SigningKeys)));
        gateway.Settings.Current.PlatformTokens!.Keys.Select(key => key.KeyId).Should().Equal(["first-key", _tokens.Key.KeyId],
            "two keys of distinct kids, the token's signer second");

        var token = _tokens.Custom(_user.Id, descriptor =>
        {
            descriptor.Audience = _tokens.Settings.Audience;
            descriptor.SigningCredentials = new SigningCredentials(
                new RsaSecurityKey(((RsaSecurityKey)_tokens.Key).Rsa) { KeyId = kid }, SecurityAlgorithms.RsaSha256);
        });
        (await UserInfoTokens.ValidateAsync(token, AccessTokenValidationFor(new SignerKeys(first.SigningKeys, _tokens.SigningKeys))))
            .IsValid.Should().BeTrue("the API tries every key it accepts when none carries the token's kid");

        (await gateway.CallerAsync("GET", "/api/v1/Auth/me", token)).Person.Should().Be(_user.Id.ToString(),
            "every accepted key is tried, not the first alone");
    }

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
