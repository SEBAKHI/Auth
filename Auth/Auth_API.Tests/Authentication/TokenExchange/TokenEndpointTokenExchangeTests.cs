using System.Net;
using Auth.Application.Features.Authentication.TokenExchange;
using Auth.Domain.Errors;
using Auth_API.Tests.Authentication.FirstParty;
using ErrorOr;
using MediatR;
using static Auth_API.Tests.Authentication.FirstParty.FirstPartyHost;

namespace Auth_API.Tests.Authentication.TokenExchange;

/// <summary>
/// OI-293 Part 3: the token endpoint's wire contract for the token-exchange grant (RFC 8693),
/// through the real <c>AuthController</c> in a test host with the mediator stubbed: which form names
/// bind, how a repeated <c>audience</c> and a present <c>resource</c> reach the grant, and what the
/// answer looks like on the wire.
/// </summary>
public class TokenEndpointTokenExchangeTests
{
    private const string GrantType = "urn:ietf:params:oauth:grant-type:token-exchange";
    private const string AccessTokenType = "urn:ietf:params:oauth:token-type:access_token";
    private const string AssertionType = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";

    private static Func<TokenExchangeCommand?> Capture(FirstPartyHost host, ErrorOr<TokenExchangeResponse> answer)
    {
        TokenExchangeCommand? captured = null;
        host.Sender
            .Setup(s => s.Send(It.IsAny<TokenExchangeCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<ErrorOr<TokenExchangeResponse>>, CancellationToken>((command, _) => captured = (TokenExchangeCommand)command)
            .ReturnsAsync(answer);
        return () => captured;
    }

    private static readonly TokenExchangeResponse Issued = new()
    {
        AccessToken = "exchanged-access-token",
        ExpiresIn = 300,
        Scope = "openid profile"
    };

    private static FormUrlEncodedContent Form(params (string Name, string Value)[] fields) =>
        new(fields.Select(field => new KeyValuePair<string, string>(field.Name, field.Value)));

    [Fact]
    public async Task TokenExchange_BindsEveryFormField_AndAnswersNoStoreWithTheFiveRfc8693Members()
    {
        await using var host = await StartAsync([ConsoleApp], cookieEnabled: false);
        var command = Capture(host, Issued);

        var response = await host.Client.PostAsync("/api/v1/auth/token", Form(
            ("grant_type", GrantType),
            ("client_assertion_type", AssertionType),
            ("client_assertion", "header.payload.signature"),
            ("client_id", "MCP"),
            ("subject_token", "subject.token.value"),
            ("subject_token_type", AccessTokenType),
            ("requested_token_type", AccessTokenType),
            ("audience", "CRM")));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (response.Headers.CacheControl?.NoStore ?? false).Should().BeTrue("RFC 6749 §5.1: a response that carries a token is never cached");
        var body = await JsonAsync(response);
        body.EnumerateObject().Select(member => member.Name)
            .Should().BeEquivalentTo("access_token", "issued_token_type", "token_type", "expires_in", "scope");
        body.GetProperty("issued_token_type").GetString().Should().Be(AccessTokenType);
        body.GetProperty("token_type").GetString().Should().Be("Bearer");

        var sent = command();
        sent.Should().NotBeNull();
        sent!.ClientAssertionType.Should().Be(AssertionType);
        sent.ClientAssertion.Should().Be("header.payload.signature");
        sent.ClientId.Should().Be("MCP");
        sent.SubjectToken.Should().Be("subject.token.value");
        sent.SubjectTokenType.Should().Be(AccessTokenType);
        sent.RequestedTokenType.Should().Be(AccessTokenType);
        sent.ActorToken.Should().BeNull();
        sent.ActorTokenType.Should().BeNull();
        sent.Audience.Should().Be("CRM");
        sent.AudienceRepeated.Should().BeFalse();
        sent.Resource.Should().BeNull();
        sent.Scope.Should().BeNull();
    }

    [Fact]
    public async Task TokenExchange_WithARepeatedAudience_TellsTheGrant()
    {
        await using var host = await StartAsync([ConsoleApp], cookieEnabled: false);
        var command = Capture(host, AuthErrors.InvalidTarget);

        var response = await host.Client.PostAsync("/api/v1/auth/token", Form(
            ("grant_type", GrantType),
            ("subject_token", "subject.token.value"),
            ("subject_token_type", AccessTokenType),
            ("audience", "CRM"),
            ("audience", "ERP")));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ProblemCodeAsync(response)).Should().Be(AuthErrors.InvalidTarget.Code);
        command()!.Audience.Should().Be("CRM", "model binding keeps the first value");
        command()!.AudienceRepeated.Should().BeTrue("a repeated audience must not pass as one");
    }

    [Fact]
    public async Task TokenExchange_WithAnEmptyResource_SendsItAsPresent()
    {
        await using var host = await StartAsync([ConsoleApp], cookieEnabled: false);
        var command = Capture(host, AuthErrors.InvalidTarget);

        await host.Client.PostAsync("/api/v1/auth/token", Form(
            ("grant_type", GrantType),
            ("subject_token", "subject.token.value"),
            ("audience", "CRM"),
            ("resource", "")));

        command()!.Resource.Should().Be(string.Empty, "present but empty is a value, never 'not sent'");
    }

    [Fact]
    public async Task TokenExchange_WithActorTokenAndScope_PassesThemForTheGrantToRefuse()
    {
        await using var host = await StartAsync([ConsoleApp], cookieEnabled: false);
        var command = Capture(host, AuthErrors.UnsupportedTokenType);

        var response = await host.Client.PostAsync("/api/v1/auth/token", Form(
            ("grant_type", GrantType),
            ("subject_token", "subject.token.value"),
            ("actor_token", "actor.token.value"),
            ("actor_token_type", AccessTokenType),
            ("scope", "openid"),
            ("audience", "CRM")));

        (await ProblemCodeAsync(response)).Should().Be(AuthErrors.UnsupportedTokenType.Code);
        // Not ContentType?.MediaType.Should(): the ?. would skip the assertion when the header is absent.
        (response.Content.Headers.ContentType?.MediaType ?? "").Should().Be("application/problem+json");
        command()!.ActorToken.Should().Be("actor.token.value");
        command()!.ActorTokenType.Should().Be(AccessTokenType);
        command()!.Scope.Should().Be("openid");
    }

    [Fact]
    public async Task AnUnknownGrant_IsStillUnsupported_AndSendsNothing()
    {
        await using var host = await StartAsync([ConsoleApp], cookieEnabled: false);

        var response = await host.Client.PostAsync("/api/v1/auth/token", Form(
            ("grant_type", "urn:ietf:params:oauth:grant-type:token-exchange-v2"),
            ("subject_token", "subject.token.value")));

        (await ProblemCodeAsync(response)).Should().Be(AuthErrors.UnsupportedGrantType.Code);
        host.Sender.Verify(s => s.Send(It.IsAny<TokenExchangeCommand>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
