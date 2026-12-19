using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Secrets.GenerateEdgeSecret;

/// <summary>
/// Command to generate the API Gateway's edge secret (OI-332 PR 2): the value a proxy or CDN in front of the gateway
/// adds to every request as its proof, so the gateway believes the client the proxy names. It is written to the
/// secrets file and returned once, to be put in the proxy's rule. Nobody is signed out. Until the proxy's rule and the
/// gateway both carry the new value, every visitor behind the proxy is counted on the proxy's addresses.
/// Requires a verified <see cref="Domain.Entities.SecretOperationChallenge"/>.
/// </summary>
/// <param name="ChallengeId">The step-up confirmation authorizing the generation.</param>
/// <param name="RequestedBy">The administrator generating the secret.</param>
public record GenerateEdgeSecretCommand(
    Guid ChallengeId,
    Guid RequestedBy) : IRequest<ErrorOr<string>>;
