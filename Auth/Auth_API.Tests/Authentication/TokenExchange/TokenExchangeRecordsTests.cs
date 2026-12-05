using Auth.Application.Features.Authentication.TokenExchange;
using Auth.Domain.Constants;

namespace Auth_API.Tests.Authentication.TokenExchange;

/// <summary>
/// OI-293 Part 3, REVIEW 194 F5: the token-exchange command and answer print no token. A request
/// is written into log lines and exception messages by name, and the command carries a person's
/// live token, a client assertion and possibly an actor token; the answer carries the issued token.
/// </summary>
public class TokenExchangeRecordsTests
{
    private const string SubjectToken = "subject.token.value";
    private const string Assertion = "assertion.header.signature";
    private const string ActorToken = "actor.token.value";
    private const string IssuedToken = "issued.token.value";

    [Fact]
    public void ToString_OfACommand_NamesNoTokenNorAssertion_ButTheRest()
    {
        var command = new TokenExchangeCommand(
            "urn:ietf:params:oauth:client-assertion-type:jwt-bearer", Assertion, "MCP", SubjectToken,
            TokenExchangeGrant.AccessTokenType, null, ActorToken, null, "CRM", false, null, null, "203.0.113.7");

        var printed = command.ToString();

        printed.Should().NotContain(SubjectToken).And.NotContain(Assertion).And.NotContain(ActorToken);
        printed.Should().Contain("SubjectToken = [redacted]").And.Contain("Audience = CRM").And.Contain("IpAddress = 203.0.113.7");
    }

    [Fact]
    public void ToString_OfAnAnswer_NamesNotTheIssuedToken_ButTheRest()
    {
        var answer = new TokenExchangeResponse { AccessToken = IssuedToken, ExpiresIn = 300, Scope = "openid" };

        var printed = answer.ToString();

        printed.Should().NotContain(IssuedToken);
        printed.Should().Contain("AccessToken = [redacted]").And.Contain("ExpiresIn = 300").And.Contain("Scope = openid");
    }
}
