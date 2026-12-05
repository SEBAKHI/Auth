using System.Text;
using System.Text.Json.Serialization;
using Auth.Domain.Constants;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Authentication.TokenExchange;

/// <summary>
/// The OAuth token-exchange grant (RFC 8693, OI-293): a server holding a delegation key, acting
/// for a person signed in to its own application, exchanges that person's access token for a
/// short access token in another application that opened itself to it. Not the authorization
/// code exchange beside it (<see cref="ExchangeAuthorizationCodeCommand"/>).
/// </summary>
/// <param name="ClientAssertionType">Must be <c>urn:ietf:params:oauth:client-assertion-type:jwt-bearer</c>.</param>
/// <param name="ClientAssertion">The assertion signed with the actor application's delegation key.</param>
/// <param name="ClientId">Optional; when sent, it must name the key's application.</param>
/// <param name="SubjectToken">The person's access token for the actor application.</param>
/// <param name="SubjectTokenType">Must be <see cref="TokenExchangeGrant.AccessTokenType"/>.</param>
/// <param name="RequestedTokenType">Absent, or <see cref="TokenExchangeGrant.AccessTokenType"/>.</param>
/// <param name="ActorToken">Never sent: the acting party is the authenticated client.</param>
/// <param name="ActorTokenType">Never sent, as <paramref name="ActorToken"/>.</param>
/// <param name="Audience">The target application's code, exactly once.</param>
/// <param name="AudienceRepeated">Whether the form carried <c>audience</c> more than once.</param>
/// <param name="Resource">Never sent: the target is named by <paramref name="Audience"/> alone.</param>
/// <param name="Scope">Never sent: the token carries the subject token's scope, narrowed to the target's.</param>
/// <param name="IpAddress">The caller's address, for the log and the audit.</param>
public sealed record TokenExchangeCommand(
    string? ClientAssertionType,
    string? ClientAssertion,
    string? ClientId,
    string? SubjectToken,
    string? SubjectTokenType,
    string? RequestedTokenType,
    string? ActorToken,
    string? ActorTokenType,
    string? Audience,
    bool AudienceRepeated,
    string? Resource,
    string? Scope,
    string? IpAddress) : IRequest<ErrorOr<TokenExchangeResponse>>
{
    /// <summary>
    /// Names the secret members without their values: a request is written into log lines and
    /// exception messages by name, and a person's live token or a client assertion acts for
    /// minutes (REVIEW 194 F5).
    /// </summary>
    private bool PrintMembers(StringBuilder builder)
    {
        builder
            .Append("ClientAssertionType = ").Append(ClientAssertionType)
            .Append(", ClientAssertion = [redacted], ClientId = ").Append(ClientId)
            .Append(", SubjectToken = [redacted], SubjectTokenType = ").Append(SubjectTokenType)
            .Append(", RequestedTokenType = ").Append(RequestedTokenType)
            .Append(", ActorToken = [redacted], ActorTokenType = ").Append(ActorTokenType)
            .Append(", Audience = ").Append(Audience)
            .Append(", AudienceRepeated = ").Append(AudienceRepeated)
            .Append(", Resource = ").Append(Resource)
            .Append(", Scope = ").Append(Scope)
            .Append(", IpAddress = ").Append(IpAddress);
        return true;
    }
}

/// <summary>
/// The token-exchange answer (RFC 8693 §2.2.1): an access token for the target application and
/// nothing to renew it with. No refresh token: the actor exchanges again, with a live subject
/// token, when it needs another.
/// </summary>
public sealed record TokenExchangeResponse
{
    [JsonPropertyName("access_token")]
    public required string AccessToken { get; init; }

    /// <summary>Always <see cref="TokenExchangeGrant.AccessTokenType"/>.</summary>
    [JsonPropertyName("issued_token_type")]
    public string IssuedTokenType { get; init; } = TokenExchangeGrant.AccessTokenType;

    [JsonPropertyName("token_type")]
    public string TokenType { get; init; } = "Bearer";

    /// <summary>Seconds; at most <see cref="TokenExchangeGrant.MaxTokenLifetime"/>, and never past the subject token.</summary>
    [JsonPropertyName("expires_in")]
    public required int ExpiresIn { get; init; }

    /// <summary>The subject token's scope narrowed to the target's allowed scopes, space-delimited.</summary>
    [JsonPropertyName("scope")]
    public required string Scope { get; init; }

    /// <summary>Names the token without its value, so no log line can carry it (REVIEW 194 F5).</summary>
    private bool PrintMembers(StringBuilder builder)
    {
        builder
            .Append("AccessToken = [redacted], IssuedTokenType = ").Append(IssuedTokenType)
            .Append(", TokenType = ").Append(TokenType)
            .Append(", ExpiresIn = ").Append(ExpiresIn)
            .Append(", Scope = ").Append(Scope);
        return true;
    }
}
