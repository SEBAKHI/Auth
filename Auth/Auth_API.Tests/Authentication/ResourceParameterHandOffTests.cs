using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Authorize;
using Auth.Application.Features.Authentication.RefreshToken;
using Auth.Application.Features.Authentication.TokenExchange;
using Auth_API.Common.FirstParty;
using Auth_API.Modules.Authentication.Contracts;
using Auth_API.Modules.Authentication.Controllers;
using Auth_API.Tests.Infrastructure;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// OI-293 P1: what the endpoints hand the commands about RFC 8707 <c>resource</c>. Model binding
/// keeps the first of several values and turns an empty one into null, so the controller counts
/// the values itself and keeps "present but empty" apart from "absent"; the handler tests build
/// their commands directly, so without these a lost count would leave CI green. The first-party
/// refresh endpoint hands over no resource at all.
/// </summary>
public class ResourceParameterHandOffTests
{
    private const string Resource = "https://mcp.example.test/mcp";

    private sealed class Sent : Exception;

    private readonly Mock<ISender> _sender = new();

    private AuthController Controller(HttpContext http)
    {
        // The command is all these tests read: the sender stops there.
        _sender.Setup(s => s.Send(It.IsAny<IRequest<It.IsAnyType>>(), It.IsAny<CancellationToken>())).Throws<Sent>();
        var settings = new Mock<IOptionsSnapshot<IdentityProviderSettings>>();
        settings.Setup(s => s.Value).Returns(new IdentityProviderSettings());
        return new AuthController(_sender.Object, settings.Object, NullLogger<AuthController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
        };
    }

    private T Handed<T>() =>
        _sender.Invocations.Should().ContainSingle().Subject.Arguments[0].Should().BeOfType<T>().Subject;

    private static HttpContext WithQuery(string query)
    {
        var http = new DefaultHttpContext { RequestServices = GatewayForwarding.ResolverOnly() };
        http.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
        http.Request.QueryString = new QueryString(query);
        return http;
    }

    private static HttpContext WithForm(params string[] resources)
    {
        var http = new DefaultHttpContext { RequestServices = GatewayForwarding.ResolverOnly() };
        http.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
        http.Request.ContentType = "application/x-www-form-urlencoded";
        http.Request.Form = new FormCollection(resources.Length == 0
            ? new Dictionary<string, StringValues>()
            : new Dictionary<string, StringValues> { ["resource"] = new StringValues(resources) });
        return http;
    }

    private Task Authorize(HttpContext http, string? boundResource) =>
        Controller(http).Authorize(
            "code", "MCP", "https://host.example.test/callback", new string('a', 43), "S256", "xyz",
            prompt: null, maxAge: null, scope: null, createOrganization: null, uiLocales: null, uiTheme: null,
            resource: boundResource, CancellationToken.None);

    public static TheoryData<string, string?, bool> AuthorizeCases => new()
    {
        { "", null, false },
        { $"?resource={Resource}", Resource, false },
        { $"?resource={Resource}&resource={Resource}", Resource, true },
        // Query keys are case-insensitive: a second spelling is a second value.
        { $"?resource={Resource}&Resource=https://evil.example.test/mcp", Resource, true },
    };

    [Fact]
    public void AuthorizeCases_HasCases() => AuthorizeCases.Count.Should().BeGreaterThan(0);

    [Theory]
    [MemberData(nameof(AuthorizeCases))]
    public async Task Authorize_HandsOverTheBoundResource_AndWhetherItWasRepeated(
        string query, string? bound, bool repeated)
    {
        var act = () => Authorize(WithQuery(query), bound);

        await act.Should().ThrowAsync<Sent>();
        var command = Handed<AuthorizeCommand>();
        command.Resource.Should().Be(bound);
        command.ResourceRepeated.Should().Be(repeated);
    }

    public static TheoryData<string[], string?, string?, bool> TokenCases => new()
    {
        { [], null, null, false },                                   // absent
        { [Resource], Resource, Resource, false },                    // once
        { [Resource, Resource], Resource, Resource, true },           // twice
        { [""], null, "", false },                                    // present but empty: never "absent"
    };

    [Fact]
    public void TokenCases_HasCases() => TokenCases.Count.Should().BeGreaterThan(0);

    [Theory]
    [MemberData(nameof(TokenCases))]
    public async Task Token_CodeGrant_HandsOverTheResource(string[] form, string? bound, string? expected, bool repeated)
    {
        var act = () => Controller(WithForm(form)).Token(
            new OAuthTokenRequest { GrantType = "authorization_code", Code = "c", Resource = bound }, CancellationToken.None);

        await act.Should().ThrowAsync<Sent>();
        var command = Handed<ExchangeAuthorizationCodeCommand>();
        command.Resource.Should().Be(expected);
        command.ResourceRepeated.Should().Be(repeated);
    }

    [Theory]
    [MemberData(nameof(TokenCases))]
    public async Task Token_RefreshGrant_HandsOverTheResource(string[] form, string? bound, string? expected, bool repeated)
    {
        var act = () => Controller(WithForm(form)).Token(
            new OAuthTokenRequest { GrantType = "refresh_token", RefreshToken = "t0", Resource = bound }, CancellationToken.None);

        await act.Should().ThrowAsync<Sent>();
        var command = Handed<RefreshTokenCommand>();
        command.Resource.Should().Be(expected);
        command.ResourceRepeated.Should().Be(repeated);
    }

    [Fact]
    public async Task FirstPartyRefresh_HandsOverNoResource_EvenWhenTheFormCarriesOne()
    {
        // T6: /auth/refresh is the platform's own refresh; it never reads the parameter.
        var reader = new RefreshCredentialReader(
            [new BodyRefreshCredentialSource(NullLogger<BodyRefreshCredentialSource>.Instance)],
            Mock.Of<IFirstPartyOriginResolver>());

        var act = () => Controller(WithForm(Resource, Resource)).RefreshToken(
            new RefreshTokenRequest { RefreshToken = "t0" }, reader, CancellationToken.None);

        await act.Should().ThrowAsync<Sent>();
        var command = Handed<RefreshTokenCommand>();
        command.Resource.Should().BeNull();
        command.ResourceRepeated.Should().BeFalse();
    }
}
