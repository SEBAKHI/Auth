using System.Security.Cryptography;
using System.Text;
using Auth.Domain.Entities;
using Auth.Shared.RateLimiting;
using Auth_API.Common.Authentication;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Authentication.OidcUserInfo;
using Auth_API.Tests.Gateway;
using Auth_API.Tests.Helpers;
using API_Gateway.Configuration;
using API_Gateway.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Auth_API.Tests.RateLimiting.Identity;

/// <summary>
/// OI-326 PR D at both hosts, on identities the API's real signer mints and keys the API's real channel
/// sends. T-D3: an identity the API signed names its person at the API (the verifier its registration
/// builds) and at the gateway (the middleware, over what its poller applied); every other one names no
/// one, and its request counts on the network. T-D4: no confusion, either way, with the platform's
/// access tokens.
/// </summary>
public sealed class RateLimitIdentityVerificationTests : IAsyncLifetime, IDisposable
{
    /// <summary>One of the five endpoints that read the identity.</summary>
    private const string Refresh = "/api/v1/Auth/refresh";

    /// <summary>An endpoint that counts a bearer's person at the API: GET auth/me.</summary>
    private const string Me = "/api/v1/Auth/me";

    private readonly UserInfoTokens _tokens = new();
    private readonly User _user = TestHelpers.CreateUser();
    private readonly GatewayChannel _gateway = new();
    private RateLimitIdentityVerifier _api = null!;

    public Task InitializeAsync()
    {
        _api = GatewayChannel.ApiIdentityVerifier(_tokens.Settings, _tokens.SigningKeys);
        return _gateway.PullAsync(GatewayChannel.ApiAnswer(_tokens.Settings, _tokens.SigningKeys));
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose() => _tokens.Dispose();

    private string Person => _user.Id.ToString();

    #region T-D3: who an identity names

    [Fact]
    public async Task AnIdentityTheApiSigned_NamesItsPerson_AtBothHosts()
    {
        var identity = _tokens.Service.GenerateRateLimitIdentity(_user.Id, DateTime.UtcNow.AddHours(10));

        (await _api.PersonAsync(identity)).Should().Be(Person);
        (await _gateway.CallerAsync("POST", Refresh, token: null, identity)).Should().Be(new GatewayCaller(HoldsKeys: true, Person: Person));
    }

    [Fact]
    public async Task AnIdentityExpiredWithinTheClockSkew_StillNamesItsPerson_AsAPlatformTokenWould()
    {
        var identity = Forged(descriptor => descriptor.Expires = DateTime.UtcNow - _tokens.Settings.ClockSkew + TimeSpan.FromSeconds(20));

        (await _api.PersonAsync(identity)).Should().Be(Person, "the platform scheme's skew");
        (await GatewayPersonAsync(identity)).Should().Be(Person);
    }

    /// <summary>Every identity the API did not sign as it signs one, by the way it differs.</summary>
    public static TheoryData<string> Refused => new()
    {
        "expired past the clock skew",
        "another issuer",
        "another audience",
        "another typ",
        "alg none",
        "HS256 keyed with the public key",
        "a key the API does not accept",
        "tampered after signing",
        "malformed",
        "two segments",
        "an empty sub",
        "no sub",
        "no exp",
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task AnIdentityTheApiDidNotSignAsItSignsOne_NamesNoOne_AtBothHosts(string how)
    {
        var identity = Forge(how);

        (await _api.PersonAsync(identity)).Should().BeNull("an identity {0} names no one at the API", how);
        var caller = await _gateway.CallerAsync("POST", Refresh, token: null, identity);
        caller.Should().Be(new GatewayCaller(HoldsKeys: true, Person: null), "and no one at the gateway: {0}", how);
        caller.Subject(Office).Key("v7:").Should().StartWith("v7:ip:", "its request counts on the network");
    }

    /// <summary>
    /// An identity outlives a session ended on the server, or a locked account, no longer than the person's
    /// access tokens do: one minted twenty minutes ago, for a session that lasts a week, ended five minutes
    /// ago with the fifteen minutes of an access token, and names no one.
    /// </summary>
    [Fact]
    public async Task AnIdentityMintedLongerAgoThanAnAccessTokenLives_NamesNoOne_AtBothHosts_ThoughItsSessionLasts()
    {
        var twentyMinutesAgo = new AdjustableTimeProvider();
        twentyMinutesAgo.Advance(TimeSpan.FromMinutes(-20));
        using var signerThen = new Auth.Infrastructure.Authentication.JwtTokenService(_tokens.Settings, _tokens.SigningKeys, liveSettings: null, clock: twentyMinutesAgo);
        var identity = signerThen.GenerateRateLimitIdentity(_user.Id, DateTime.UtcNow.AddDays(7));
        _tokens.Settings.AccessTokenLifetime.Should().Be(TimeSpan.FromMinutes(15));

        (await _api.PersonAsync(identity)).Should().BeNull("its access token's fifteen minutes and the skew have passed");
        (await GatewayPersonAsync(identity)).Should().BeNull("at the gateway too");
    }

    /// <summary>A key the API withdrew in a rotation verifies no identity, at the API at once and at the gateway after its next pull.</summary>
    [Fact]
    public async Task AnIdentitySignedWithAKeyTheApiWithdrew_NamesNoOne_AtBothHosts()
    {
        using var next = new UserInfoTokens();
        var identity = _tokens.Service.GenerateRateLimitIdentity(_user.Id, DateTime.UtcNow.AddHours(10));
        (await GatewayPersonAsync(identity)).Should().Be(Person, "while the key is held");

        // The rotation: the API's key set now holds the next key alone.
        var rotated = GatewayChannel.ApiIdentityVerifier(_tokens.Settings, next.SigningKeys);
        await _gateway.PullAsync(GatewayChannel.ApiAnswer(_tokens.Settings, next.SigningKeys));

        (await rotated.PersonAsync(identity)).Should().BeNull("the API accepts no identity under a key it withdrew");
        (await GatewayPersonAsync(identity)).Should().BeNull("nor does the gateway, once it pulled the set without it");
    }

    /// <summary>
    /// Deviation row 482: keys the gateway can no longer confirm are dropped after the poll interval and
    /// the five minutes the API lets its keys be reused, and an identity under them names no one.
    /// </summary>
    [Fact]
    public async Task AnIdentity_NamesNoOne_AtTheGateway_OnceItDroppedTheKeysByTheirLifetime()
    {
        var gateway = new GatewayChannel();
        gateway.Clock.Advance(TimeSpan.Zero);
        await gateway.PullAsync(GatewayChannel.ApiAnswer(_tokens.Settings, _tokens.SigningKeys));
        var identity = _tokens.Service.GenerateRateLimitIdentity(_user.Id, DateTime.UtcNow.AddHours(10));
        (await gateway.CallerAsync("POST", Refresh, token: null, identity)).Person.Should().Be(Person);

        gateway.Clock.Advance(GatewayChannel.PollInterval + GatewayRuntimeSettingsPoller.ApiKeyReuse + TimeSpan.FromSeconds(1));
        await gateway.FailedPullAsync();

        gateway.Settings.Current.PlatformTokens.Should().BeNull("the keys outlived their lifetime unconfirmed");
        (await gateway.CallerAsync("POST", Refresh, token: null, identity)).Should().Be(default(GatewayCaller),
            "with no keys, no identity is verified, and every bucket counts the network as before");
    }

    #endregion

    #region T-D4: no confusion either way

    /// <summary>The identity sent as a bearer token is no credential: no scheme accepts it, and the gateway counts no person.</summary>
    [Fact]
    public async Task TheIdentityAsABearerToken_IsRefusedByEveryScheme_AndNamesNoOneAtTheGateway()
    {
        var identity = _tokens.Service.GenerateRateLimitIdentity(_user.Id, DateTime.UtcNow.AddHours(10));
        using var services = ApiSchemes();

        foreach (var parameters in new[]
                 {
                     AccessTokenValidation.Platform(_tokens.Settings, _tokens.SigningKeys),
                     AccessTokenValidation.UserInfo(_tokens.Settings, _tokens.SigningKeys),
                     AccessTokenValidation.Machine(_tokens.Settings, _tokens.SigningKeys),
                 })
        {
            (await UserInfoTokens.ValidateAsync(identity, parameters)).IsValid.Should().BeFalse("no bearer scheme accepts the identity");
        }

        (await services.GetRequiredService<Auth.Application.Interfaces.IIssuedAccessTokenValidator>().ValidateAsync(identity))
            .IsError.Should().BeTrue("revocation takes it for no token this server issued");
        (await _gateway.CallerAsync("GET", Me, identity)).Should().Be(new GatewayCaller(HoldsKeys: true, Person: null),
            "as a bearer, at the gateway, it names no one");
    }

    /// <summary>
    /// A platform access token in the identity's cookie is no identity, nor is one with the identity's
    /// type but the platform's audience: the audience is checked as well as the type. And the platform
    /// scheme, which checks the type too since the review of #231 (R2-2), takes only the access token.
    /// </summary>
    [Theory]
    [InlineData("a platform access token")]
    [InlineData("a platform token re-typed as an identity")]
    [InlineData("an application's access token")]
    public async Task AnAccessTokenInTheIdentitysCookie_NamesNoOne_AtBothHosts(string what)
    {
        var token = what switch
        {
            "a platform access token" => _tokens.ForPlatform(_user),
            "a platform token re-typed as an identity" => Forged(descriptor => descriptor.Audience = _tokens.Settings.Audience),
            _ => _tokens.ForApplication(_user, scope: "openid"),
        };
        (await UserInfoTokens.ValidateAsync(token, AccessTokenValidation.Platform(_tokens.Settings, _tokens.SigningKeys))).IsValid
            .Should().Be(what == "a platform access token", "{0} is signed with the platform's own key, and only an access token has an access token's type and the platform's audience", what);

        (await _api.PersonAsync(token)).Should().BeNull("{0} is no identity at the API", what);
        (await GatewayPersonAsync(token)).Should().BeNull("nor at the gateway");
    }

    /// <summary>
    /// Review of #231 (R2-2): the platform scheme checks the type at both hosts, so whatever audience an
    /// administrator saves for it, the identity is no credential. With the identity's own audience, and with a
    /// trailing slash (which the library ignores), the platform scheme refuses the identity and still accepts
    /// an access token; and the API still starts.
    /// </summary>
    [Theory]
    [InlineData("urn:authsystem:rate-limit-identity")]
    [InlineData("urn:authsystem:rate-limit-identity/")]
    public async Task APlatformAudienceEqualToTheIdentitys_StillRefusesTheIdentity_AndAcceptsAnAccessToken_AtBothHosts(string audience)
    {
        using var tokens = new UserInfoTokens(platformAudience: audience);
        var identity = tokens.Service.GenerateRateLimitIdentity(_user.Id, DateTime.UtcNow.AddHours(10));
        var accessToken = tokens.ForPlatform(_user);

        var build = () => new ServiceCollection().AddAuthSystemBearerSchemes(tokens.Settings, tokens.SigningKeys);
        build.Should().NotThrow("a saved audience never keeps the API from starting");

        var platform = AccessTokenValidation.Platform(tokens.Settings, tokens.SigningKeys);
        (await UserInfoTokens.ValidateAsync(identity, platform)).IsValid.Should().BeFalse("the identity's type is no access token's");
        (await UserInfoTokens.ValidateAsync(accessToken, platform)).IsValid.Should().BeTrue("an access token for that audience still opens the API");

        var gateway = new GatewayChannel();
        await gateway.PullAsync(GatewayChannel.ApiAnswer(tokens.Settings, tokens.SigningKeys));
        (await gateway.CallerAsync("GET", Me, identity)).Person.Should().BeNull("as a bearer, at the gateway, it names no one");
        (await gateway.CallerAsync("GET", Me, accessToken)).Person.Should().Be(Person, "and the access token names its person");
    }

    #endregion

    private static readonly Auth.Shared.RateLimiting.RateLimitAddress Office = Auth.Shared.RateLimiting.RateLimitAddress.Parse("198.51.100.7");

    private async Task<string?> GatewayPersonAsync(string identity) =>
        (await _gateway.CallerAsync("POST", Refresh, token: null, identity)).Person;

    private ServiceProvider ApiSchemes()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthSystemBearerSchemes(_tokens.Settings, _tokens.SigningKeys);
        return services.BuildServiceProvider();
    }

    /// <summary>An identity as the API signs one (<c>JwtTokenService.GenerateRateLimitIdentity</c>), then changed.</summary>
    private string Forged(Action<SecurityTokenDescriptor> change)
    {
        var descriptor = new SecurityTokenDescriptor
        {
            TokenType = RateLimitIdentity.TokenType,
            Issuer = _tokens.Settings.Issuer,
            Audience = RateLimitIdentity.Audience,
            Expires = DateTime.UtcNow.AddHours(10),
            Claims = new Dictionary<string, object> { ["sub"] = Person },
            SigningCredentials = _tokens.SigningKeys.Current,
        };
        change(descriptor);
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(descriptor);
    }

    private string Forge(string how) => how switch
    {
        "expired past the clock skew" => Forged(descriptor => descriptor.Expires = DateTime.UtcNow - _tokens.Settings.ClockSkew - TimeSpan.FromMinutes(1)),
        "another issuer" => Forged(descriptor => descriptor.Issuer = "https://issuer.example.net"),
        "another audience" => Forged(descriptor => descriptor.Audience = "urn:authsystem:another-purpose"),
        "another typ" => Forged(descriptor => descriptor.TokenType = "JWT"),
        "alg none" => Forged(descriptor => descriptor.SigningCredentials = null),
        "HS256 keyed with the public key" => Forged(descriptor => descriptor.SigningCredentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(PublicKeyPem())) { KeyId = _tokens.SigningKeys.Current.Key.KeyId },
            SecurityAlgorithms.HmacSha256)),
        "a key the API does not accept" => Forged(descriptor => descriptor.SigningCredentials = new SigningCredentials(
            new RsaSecurityKey(RSA.Create(2048)) { KeyId = _tokens.SigningKeys.Current.Key.KeyId }, SecurityAlgorithms.RsaSha256)),
        "tampered after signing" => Tampered(Forged(_ => { })),
        "malformed" => "not-a-token",
        "two segments" => "eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiJ4In0",
        "an empty sub" => Forged(descriptor => descriptor.Claims = new Dictionary<string, object> { ["sub"] = "" }),
        "no sub" => Forged(descriptor => descriptor.Claims = new Dictionary<string, object> { ["name"] = "nobody" }),
        "no exp" => Forged(descriptor => descriptor.Expires = null),
        _ => throw new ArgumentOutOfRangeException(nameof(how), how, null),
    };

    /// <summary>The token with its payload's <c>sub</c> swapped for another person's, the signature kept.</summary>
    private static string Tampered(string token)
    {
        var parts = token.Split('.');
        var payload = Encoding.UTF8.GetString(Base64UrlEncoder.DecodeBytes(parts[1]));
        var json = System.Text.Json.Nodes.JsonNode.Parse(payload)!;
        json["sub"] = Guid.NewGuid().ToString();
        return $"{parts[0]}.{Base64UrlEncoder.Encode(json.ToJsonString())}.{parts[2]}";
    }

    /// <summary>The PEM of the API's public key, the HMAC secret an algorithm-confusion attack would use.</summary>
    private string PublicKeyPem()
    {
        var key = (RsaSecurityKey)_tokens.SigningKeys.PublishedKeys(DateTimeOffset.UtcNow)[0];
        using var rsa = RSA.Create(key.Rsa?.ExportParameters(false) ?? key.Parameters);
        return rsa.ExportSubjectPublicKeyInfoPem();
    }
}
