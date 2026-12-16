using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Infrastructure.Authentication;
using Auth.Sdk;
using Auth.Sdk.Extensions;
using Auth_API.Common.Authentication;
using Auth_API.Tests.Helpers;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Auth_API.Tests.Sdk;

/// <summary>
/// OI-155 PR B2: the logout token of back-channel logout (TB2-3), and why it is never a bearer
/// token (TB2-7, K3). It carries the application's own audience under the same key, so only its
/// type tells it from an access token: the SDK's bearer scheme (SDK 2.2), IAM's userinfo scheme,
/// introspection and the platform scheme must all refuse it.
/// </summary>
/// <remarks>
/// The harness of <see cref="MachineTokenAtAnSdkApplicationTests"/>: real tokens from
/// <see cref="JwtTokenService"/>, validated by <c>AddAuthSystemAuthentication</c> in a real
/// pipeline, with the signing key supplied locally. Deliberate break: the SDK's
/// <c>ValidTypes</c> removed, the bearer test turns red (a 200).
/// </remarks>
public sealed class LogoutTokenTests : IAsyncLifetime, IDisposable
{
    private const string Issuer = "https://auth.example.com";
    private const string Audience = "CRM";

    private readonly JwtSettings _settings = new()
    {
        Issuer = Issuer,
        Audience = "auth-platform",
        KeyId = "test-key",
        PrivateKeyPem = TestSigningKeys.NewPrivateKeyPem()
    };

    private readonly JwtTokenService _issuer;
    private IHost _host = null!;
    private HttpClient _client = null!;

    public LogoutTokenTests()
    {
        _issuer = TestSigningKeys.Service(_settings);
    }

    public async Task InitializeAsync()
    {
        _host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddLogging(b => b.SetMinimumLevel(LogLevel.None));
                    services.AddRouting();
                    services.AddAuthorization();
                    services.AddAuthSystemAuthentication(options =>
                    {
                        options.BaseUrl = Issuer;
                        options.Issuer = Issuer;
                        options.Audience = Audience;
                    });
                    services.Configure<JwtBearerOptions>(AuthSystemConstants.BearerScheme, jwt =>
                    {
                        var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
                        configuration.SigningKeys.Add(_issuer.SigningKeys.Current.Key);
                        jwt.Configuration = configuration;
                    });
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapGet("/signed-in", () => "ok").RequireAuthorization());
                }))
            .StartAsync();

        _client = _host.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.StopAsync();
        _host.Dispose();
    }

    public void Dispose() => _issuer.Dispose();

    private async Task<HttpStatusCode> GetAsync(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/signed-in");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _client.SendAsync(request);
        return response.StatusCode;
    }

    private string ApplicationAccessToken(Guid sessionId) => _issuer.GenerateAccessToken(
        TestHelpers.CreateUser(email: "user@example.com"),
        permissions: [],
        roles: [],
        authentication: AccessTokenAuthentication.Unrecorded,
        sessionId: sessionId,
        organizationPermissions: null,
        audience: Audience,
        scope: "openid");

    // --- TB2-7: never a bearer token ---

    [Fact]
    public async Task TheSdk_RefusesALogoutTokenAsABearerToken_WhereTheApplicationsOwnTokenIsAccepted()
    {
        var sessionId = Guid.NewGuid();

        // The control: the same issuer, key, audience and session, accepted. Without it the 401
        // below could be a host that accepts nothing.
        (await GetAsync(ApplicationAccessToken(sessionId))).Should().Be(HttpStatusCode.OK);

        var logoutToken = _issuer.GenerateLogoutToken(Audience, Guid.NewGuid(), sessionId);
        (await GetAsync(logoutToken)).Should().Be(HttpStatusCode.Unauthorized);
    }

    /// <summary>
    /// OI-326 PR D, T-D4: the rate-limit identity is never a bearer token at an application either. As the
    /// API mints it, its audience is one no application has; aimed at the application's own audience under
    /// the same key, its type still tells it from an access token.
    /// </summary>
    [Fact]
    public async Task TheSdk_RefusesARateLimitIdentityAsABearerToken_WhereTheApplicationsOwnTokenIsAccepted()
    {
        var person = Guid.NewGuid();
        (await GetAsync(ApplicationAccessToken(Guid.NewGuid()))).Should().Be(HttpStatusCode.OK, "the control");

        (await GetAsync(_issuer.GenerateRateLimitIdentity(person, DateTime.UtcNow.AddHours(1)))).Should().Be(HttpStatusCode.Unauthorized,
            "the identity as the API mints it");
        var aimedAtTheApplication = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
        {
            TokenType = Auth.Shared.RateLimiting.RateLimitIdentity.TokenType,
            Issuer = Issuer,
            Audience = Audience,
            Expires = DateTime.UtcNow.AddMinutes(15),
            Claims = new Dictionary<string, object> { ["sub"] = person.ToString() },
            SigningCredentials = _issuer.SigningKeys.Current,
        });
        (await GetAsync(aimedAtTheApplication)).Should().Be(HttpStatusCode.Unauthorized, "its type is no access token's");
        AuthSystemConstants.AccessTokenTypes.Should().NotContain(Auth.Shared.RateLimiting.RateLimitIdentity.TokenType);
    }

    [Fact]
    public void TheSdksTokenTypes_AreTheServersAccessTokenTypes()
    {
        AuthSystemConstants.AccessTokenTypes.Should().Equal(AccessTokenValidation.AppAccessTokenTypes);
        AuthSystemConstants.AccessTokenTypes.Should().NotContain(BackchannelLogoutTokens.TokenType);
    }

    [Fact]
    public async Task IamsUserInfoScheme_AndIntrospection_RefuseALogoutToken_ByItsType()
    {
        var keys = _issuer.SigningKeys;
        var logoutToken = _issuer.GenerateLogoutToken(Audience, Guid.NewGuid(), Guid.NewGuid());
        var accessToken = ApplicationAccessToken(Guid.NewGuid());
        var handler = new JsonWebTokenHandler { MapInboundClaims = false };

        // The control, for both: the application's access token passes.
        (await handler.ValidateTokenAsync(accessToken, AccessTokenValidation.UserInfo(_settings, keys))).IsValid.Should().BeTrue();

        var userInfo = await handler.ValidateTokenAsync(logoutToken, AccessTokenValidation.UserInfo(_settings, keys));
        userInfo.IsValid.Should().BeFalse();
        userInfo.Exception.Should().BeOfType<SecurityTokenInvalidTypeException>();

        // Introspection validates over the userinfo scheme's parameters.
        var introspection = new ApplicationAccessTokenValidator(AccessTokenValidation.UserInfo(_settings, keys));
        (await introspection.ValidateAsync(accessToken)).IsError.Should().BeFalse();
        (await introspection.ValidateAsync(logoutToken)).IsError.Should().BeTrue();
    }

    [Fact]
    public async Task IamsPlatformScheme_RefusesALogoutToken()
    {
        var keys = _issuer.SigningKeys;
        var handler = new JsonWebTokenHandler { MapInboundClaims = false };

        // A logout token always carries an application's audience: the sender tells no platform
        // app (its sessions have no application), so the platform audience is never on one.
        var result = await handler.ValidateTokenAsync(
            _issuer.GenerateLogoutToken(Audience, Guid.NewGuid(), Guid.NewGuid()),
            AccessTokenValidation.Platform(_settings, keys));

        result.IsValid.Should().BeFalse("the platform scheme takes the platform audience only");
    }

    // --- TB2-3: the token's shape ---

    [Fact]
    public async Task TheLogoutToken_VerifiesAgainstThePublishedKeySet_AndCarriesExactlyTheSpecifiedClaims()
    {
        var subject = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var token = _issuer.GenerateLogoutToken(Audience, subject, sessionId);

        var keySet = new JsonWebKeySet(_issuer.GetJwks());
        var result = await new JsonWebTokenHandler { MapInboundClaims = false }.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = Issuer,
            ValidAudience = Audience,
            IssuerSigningKeys = keySet.GetSigningKeys(),
            ValidTypes = [BackchannelLogoutTokens.TokenType],
            ValidAlgorithms = ["RS256"],
        });
        result.IsValid.Should().BeTrue(result.Exception?.Message);

        var jwt = new JsonWebToken(token);
        jwt.Typ.Should().Be("logout+jwt");
        jwt.Alg.Should().Be("RS256");
        jwt.Kid.Should().Be(_issuer.SigningKeys.Current.Key.KeyId).And.NotBeNullOrEmpty();

        using var payload = JsonDocument.Parse(Base64UrlEncoder.Decode(jwt.EncodedPayload));
        var claims = payload.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        claims.Should().BeEquivalentTo(["iss", "aud", "iat", "exp", "jti", "sub", "sid", "events"]);
        claims.Should().NotContain("nonce");

        var root = payload.RootElement;
        root.GetProperty("aud").GetString().Should().Be(Audience);
        root.GetProperty("sub").GetString().Should().Be(subject.ToString());
        root.GetProperty("sid").GetString().Should().Be(sessionId.ToString());
        (root.GetProperty("exp").GetInt64() - root.GetProperty("iat").GetInt64()).Should().Be(120);
        Guid.TryParse(root.GetProperty("jti").GetString(), out _).Should().BeTrue();

        var events = root.GetProperty("events");
        events.ValueKind.Should().Be(JsonValueKind.Object);
        events.EnumerateObject().Select(e => e.Name).Should().Equal("http://schemas.openid.net/event/backchannel-logout");
        var member = events.GetProperty("http://schemas.openid.net/event/backchannel-logout");
        member.ValueKind.Should().Be(JsonValueKind.Object);
        member.EnumerateObject().Should().BeEmpty();
    }

    [Fact]
    public void TheLogoutTokensSid_IsTheAccessTokensSid_OfTheSameSession()
    {
        var sessionId = Guid.NewGuid();

        var accessSid = new JsonWebToken(ApplicationAccessToken(sessionId)).GetClaim(JwtClaimNames.Sid).Value;
        var logoutSid = new JsonWebToken(_issuer.GenerateLogoutToken(Audience, Guid.NewGuid(), sessionId)).GetClaim(JwtClaimNames.Sid).Value;

        logoutSid.Should().Be(accessSid);
    }

    [Fact]
    public void EachToken_HasItsOwnJti()
    {
        var sessionId = Guid.NewGuid();
        var subject = Guid.NewGuid();

        var jtis = Enumerable.Range(0, 3)
            .Select(_ => new JsonWebToken(_issuer.GenerateLogoutToken(Audience, subject, sessionId)).Id)
            .ToList();

        jtis.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void TheFixedValues_AreTheSpecifications()
    {
        BackchannelLogoutTokens.TokenType.Should().Be("logout+jwt");
        BackchannelLogoutTokens.EventType.Should().Be("http://schemas.openid.net/event/backchannel-logout");
        BackchannelLogoutTokens.FormField.Should().Be("logout_token");
        BackchannelLogoutTokens.TokenLifetime.Should().Be(TimeSpan.FromMinutes(2));
        JwtClaimNames.Events.Should().Be("events");
    }
}
