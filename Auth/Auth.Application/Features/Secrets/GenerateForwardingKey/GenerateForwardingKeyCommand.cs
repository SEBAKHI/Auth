using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Secrets.GenerateForwardingKey;

/// <summary>
/// Command to regenerate the key the API Gateway signs each request's client address with (OI-332). The new
/// key is written to the secrets file and never returned: the API and the gateway each read it at startup.
/// Nobody is signed out. Restart the API, then the gateway right after it: until the gateway carries the new
/// key, its proofs do not verify, and every request is counted on the gateway's own address.
/// Requires a verified <see cref="Domain.Entities.SecretOperationChallenge"/>.
/// </summary>
/// <param name="ChallengeId">The step-up confirmation authorizing this rotation.</param>
/// <param name="RequestedBy">The administrator performing the rotation.</param>
public record GenerateForwardingKeyCommand(
    Guid ChallengeId,
    Guid RequestedBy) : IRequest<ErrorOr<Success>>;
