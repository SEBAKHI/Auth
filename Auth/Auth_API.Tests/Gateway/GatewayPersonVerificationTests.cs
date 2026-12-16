using System.Text;
using API_Gateway.RateLimiting;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth_API.Tests.Authentication.OidcUserInfo;
using Auth_API.Tests.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Microsoft.IdentityModel.Tokens;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// OI-326 PR C at the gateway, on tokens the API's real signer mints and keys the API's real channel
/// sends. T-G1: a platform token the API's Bearer scheme verifies counts on its holder, and every other
/// token counts on the network, exactly where the API's own platform parameters refuse it. T-G2: the
/// person counts on every endpoint but those the API counts on the network. T-G6: the request goes on
/// as it came, whatever its token.
/// </summary>
public sealed class GatewayPersonVerificationTests : IAsyncLifetime, IDisposable
{
    /// <summary>An endpoint that counts the person at the API: GET auth/me.</summary>
    private const string Me = "/api/v1/Auth/me";

    private readonly UserInfoTokens _tokens = new();
    private readonly User _user = TestHelpers.CreateUser();
    private readonly GatewayChannel _gateway = new();

    public Task InitializeAsync() => _gateway.PullAsync(GatewayChannel.ApiAnswer(_tokens.Settings, _tokens.SigningKeys));

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose() => _tokens.Dispose();

    #region T-G1: who is a person

    [Fact]
    public async Task APlatformToken_TheApiVerifies_CountsOnItsHolder()
    {
        var token = _tokens.ForPlatform(_user);
        (await UserInfoTokens.ValidateAsync(token, _tokens.PlatformParameters)).IsValid.Should().BeTrue();

        (await _gateway.CallerAsync("GET", Me, token)).Should().Be(new GatewayCaller(HoldsKeys: true, Person: _user.Id.ToString()));
    }

    [Fact]
    public async Task APlatformToken_ExpiredWithinTheClockSkew_StillCountsOnItsHolder_AsTheApiStillAcceptsIt()
    {
        var token = PlatformShaped(expires: DateTime.UtcNow - _tokens.Settings.ClockSkew + TimeSpan.FromSeconds(20));
        (await UserInfoTokens.ValidateAsync(token, _tokens.PlatformParameters)).IsValid.Should().BeTrue("the skew the API was built with");

        (await _gateway.CallerAsync("GET", Me, token)).Person.Should().Be(_user.Id.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("a-kid-the-set-does-not-hold")]
    public async Task APlatformToken_WithNoKidOrOneTheSetDoesNotHold_IsVerifiedAgainstEveryAcceptedKey_AsAtTheApi(string? kid)
    {
        var token = SignedByTheRing(kid);
        (await UserInfoTokens.ValidateAsync(token, _tokens.PlatformParameters)).IsValid.Should().BeTrue("the API tries every key it accepts");

        (await _gateway.CallerAsync("GET", Me, token)).Person.Should().Be(_user.Id.ToString());
    }

    [Fact]
    public async Task APlatformToken_WithNoSubject_CountsOnTheNetwork_AsAtTheApi()
    {
        var token = _tokens.Custom(_user.Id, descriptor =>
        {
            descriptor.Audience = _tokens.Settings.Audience;
            descriptor.Claims.Remove("sub");
        });
        (await UserInfoTokens.ValidateAsync(token, _tokens.PlatformParameters)).IsValid.Should().BeTrue(
            "the scheme verifies it; the API's Caller then finds no sub and counts the network");

        (await _gateway.CallerAsync("GET", Me, token)).Should().Be(new GatewayCaller(HoldsKeys: true, Person: null),
            "no sub, no person: never one partition for every such token");
    }

    [Theory]
    [InlineData("expired after the clock skew")]
    [InlineData("another issuer")]
    [InlineData("an application's audience")]
    [InlineData("a machine token")]
    [InlineData("a delegated token")]
    [InlineData("a back-channel logout token")]
    [InlineData("a signature that does not verify")]
    [InlineData("a key the API does not accept")]
    [InlineData("a key the API does not accept, with no kid")]
    [InlineData("alg none")]
    [InlineData("HS256 keyed with the public key")]
    [InlineData("malformed")]
    public async Task ATokenTheApisPlatformSchemeRefuses_CountsOnTheNetwork(string kind)
    {
        var token = Token(kind);
        (await UserInfoTokens.ValidateAsync(token, _tokens.PlatformParameters)).IsValid.Should().BeFalse("the API refuses {0} too", kind);

        (await _gateway.CallerAsync("GET", Me, token)).Should().Be(new GatewayCaller(HoldsKeys: true, Person: null),
            "{0} is no platform token the API verifies", kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Basic dXNlcjpwYXNz")]
    [InlineData("Bearer")]
    [InlineData("Bearer    ")]
    public async Task NoBearerToken_CountsOnTheNetwork(string? authorization)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Request.Path = Me;
        if (authorization is not null)
        {
            context.Request.Headers.Authorization = authorization;
        }

        await new GatewayCallerMiddleware(_ => Task.CompletedTask, _gateway.Settings).InvokeAsync(context);

        GatewayCaller.Of(context).Should().Be(new GatewayCaller(HoldsKeys: true, Person: null));
    }

    [Fact]
    public async Task ATokenInTheQueryOrACookie_IsNeverRead()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Request.Path = Me;
        context.Request.QueryString = new QueryString("?access_token=" + _tokens.ForPlatform(_user));
        context.Request.Headers.Cookie = "access_token=" + _tokens.ForPlatform(_user);

        await new GatewayCallerMiddleware(_ => Task.CompletedTask, _gateway.Settings).InvokeAsync(context);

        GatewayCaller.Of(context).Person.Should().BeNull("only the Authorization: Bearer header carries a token, as at the API");
    }

    #endregion

    #region T-G2: where the person counts (I1)

    [Theory]
    [InlineData("POST", "/api/v1/Auth/login")]
    [InlineData("GET", "/api/v1/Invitations/AN-INVITATION-TOKEN")]
    [InlineData("GET", "/api/v1/Applications/shop/login-design")]
    [InlineData("POST", "/api/v1/Users/6f9619ff-8b86-d011-b42d-00c04fc964ff/password-reset")]
    [InlineData("GET", "/API/V1/AUTH/AUTHORIZE/")]
    [InlineData("GET", "/.well-known/jwks.json")]
    public async Task AValidToken_OnAnEndpointTheApiCountsOnTheNetwork_CountsOnTheNetwork(string method, string path) =>
        (await _gateway.CallerAsync(method, path, _tokens.ForPlatform(_user))).Should().Be(new GatewayCaller(HoldsKeys: true, Person: null),
            "the API counts {0} {1} on the network even for a verified person (I1)", method, path);

    [Theory]
    [InlineData("POST", "/api/v1/Auth/logout")]
    [InlineData("POST", "/api/v1/Invitations/AN-INVITATION-TOKEN/accept")]
    [InlineData("GET", "/api/v1/applications/6f9619ff-8b86-d011-b42d-00c04fc964ff/login-designs")]
    [InlineData("GET", Me)]
    [InlineData("POST", "/api/v1/Users/not-a-guid/password-reset")]
    [InlineData("GET", "/api/v1/no-endpoint-here")]
    public async Task AValidToken_OnAnEndpointTheApiCountsOnThePerson_OrOnNoEndpoint_CountsOnItsHolder(string method, string path) =>
        (await _gateway.CallerAsync(method, path, _tokens.ForPlatform(_user))).Person.Should().Be(_user.Id.ToString(),
            "{0} {1} counts the person, or has no endpoint behind it", method, path);

    #endregion

    #region T-G6: the request goes on as it came

    [Theory]
    [InlineData("a platform token")]
    [InlineData("malformed")]
    [InlineData("a signature that does not verify")]
    [InlineData("a token of 300 KB")]
    public async Task TheRequest_GoesOnAsItCame_WhateverItsToken(string kind)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/v1/Auth/logout";
        context.Request.QueryString = new QueryString("?a=1");
        context.Request.Headers.Authorization = "Bearer " + (kind == "a token of 300 KB" ? new string('a', 300 * 1024) : Token(kind));
        context.Request.Headers["X-Other"] = "kept";
        var body = Encoding.UTF8.GetBytes("""{"a":1}""");
        context.Request.Body = new MemoryStream(body);
        var before = context.Request.Headers.ToDictionary(header => header.Key, header => header.Value.ToString());

        HttpContext? passed = null;
        await new GatewayCallerMiddleware(next =>
        {
            passed = next;
            return Task.CompletedTask;
        }, _gateway.Settings).InvokeAsync(context);

        passed.Should().BeSameAs(context);
        context.Request.Headers.ToDictionary(header => header.Key, header => header.Value.ToString()).Should().Equal(before,
            "the Authorization header and every other header go on as they came");
        context.Request.Method.Should().Be("POST");
        context.Request.Path.Value.Should().Be("/api/v1/Auth/logout");
        context.Request.QueryString.Value.Should().Be("?a=1");
        context.Request.Body.Position.Should().Be(0, "the body is not read");
        ((MemoryStream)context.Request.Body).ToArray().Should().Equal(body);
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK, "a token never refuses a request");
        context.Response.Headers.Should().BeEmpty();
    }

    #endregion

    #region Tokens

    private string Token(string kind) => kind switch
    {
        "a platform token" => _tokens.ForPlatform(_user),
        "expired after the clock skew" => PlatformShaped(expires: DateTime.UtcNow - _tokens.Settings.ClockSkew - TimeSpan.FromMinutes(1)),
        "another issuer" => AnotherIssuer(),
        "an application's audience" => _tokens.ForApplication(_user, "openid"),
        "a machine token" => _tokens.Service.GenerateMachineAccessToken(UserInfoTokens.Application, MachineClients.Scopes.All),
        "a delegated token" => _tokens.Service.GenerateDelegatedAccessToken(
            _user, new TokenClaims(["crm-agent"], ["crm:contacts:read"], [], null), Guid.NewGuid(), UserInfoTokens.Application,
            "openid", "agent", DateTime.UtcNow.AddMinutes(5), requestsPerMinutePerPerson: 60),
        "a back-channel logout token" => _tokens.Service.GenerateLogoutToken(UserInfoTokens.Application, _user.Id, Guid.NewGuid()),
        "a signature that does not verify" => SignatureChanged(_tokens.ForPlatform(_user)),
        "a key the API does not accept" => ForeignKey(),
        "a key the API does not accept, with no kid" => ForeignKeyWithoutKid(),
        "alg none" => Unsigned(_tokens.ForPlatform(_user)),
        "HS256 keyed with the public key" => _tokens.Custom(_user.Id, descriptor =>
        {
            descriptor.Audience = _tokens.Settings.Audience;
            descriptor.SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_tokens.Service.GetPublicKeyPem())) { KeyId = _tokens.Key.KeyId },
                SecurityAlgorithms.HmacSha256);
        }),
        "malformed" => "not.a-token",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>
    /// A platform token whose times are earlier than now: the signer mints with the clock it reads, so
    /// the same claims are signed with the same key, with the times moved.
    /// </summary>
    private string PlatformShaped(DateTime expires) => _tokens.Custom(_user.Id, descriptor =>
    {
        descriptor.Audience = _tokens.Settings.Audience;
        descriptor.IssuedAt = expires.AddMinutes(-15);
        descriptor.NotBefore = expires.AddMinutes(-15);
        descriptor.Expires = expires;
    });

    /// <summary>A platform token of the API's real signer, with its key, under another issuer.</summary>
    private string AnotherIssuer()
    {
        using var other = TestSigningKeys.Service(new JwtSettings
        {
            Issuer = "https://elsewhere.example.org",
            Audience = _tokens.Settings.Audience,
            KeyId = _tokens.Settings.KeyId,
            PrivateKeyPem = _tokens.Settings.PrivateKeyPem,
        });
        return other.GenerateAccessToken(_user, ["users:read"], ["Admin"], AccessTokenAuthentication.Unrecorded, sessionId: Guid.NewGuid());
    }

    /// <summary>A platform token of a real signer whose key the API never accepted, with the same kid.</summary>
    private string ForeignKey()
    {
        using var stranger = new UserInfoTokens();
        return stranger.ForPlatform(_user);
    }

    /// <summary>
    /// A platform token signed with the ring's key under <paramref name="kid"/>, or with no kid: one the
    /// API verifies against every key it accepts, as it does when no key carries the token's kid.
    /// </summary>
    private string SignedByTheRing(string? kid) => _tokens.Custom(_user.Id, descriptor =>
    {
        descriptor.Audience = _tokens.Settings.Audience;
        descriptor.SigningCredentials = new SigningCredentials(
            new RsaSecurityKey(((RsaSecurityKey)_tokens.Key).Rsa) { KeyId = kid }, SecurityAlgorithms.RsaSha256);
    });

    /// <summary>A platform token of a key the API never accepted, with no kid, so every accepted key is tried.</summary>
    private string ForeignKeyWithoutKid()
    {
        using var stranger = new UserInfoTokens();
        return stranger.Custom(_user.Id, descriptor =>
        {
            descriptor.Audience = stranger.Settings.Audience;
            descriptor.SigningCredentials = new SigningCredentials(
                new RsaSecurityKey(((RsaSecurityKey)stranger.Key).Rsa) { KeyId = null }, SecurityAlgorithms.RsaSha256);
        });
    }

    /// <summary>The token with the first character of its signature changed: every bit of it counts.</summary>
    private static string SignatureChanged(string token)
    {
        var signature = token.LastIndexOf('.') + 1;
        return token[..signature] + (token[signature] == 'A' ? 'B' : 'A') + token[(signature + 1)..];
    }

    /// <summary>The token's claims under <c>alg: none</c>, with no signature.</summary>
    private static string Unsigned(string token) =>
        $"{Base64UrlEncoder.Encode("""{"alg":"none","typ":"JWT"}""")}.{token.Split('.')[1]}.";

    #endregion
}
