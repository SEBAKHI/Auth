using System.Security.Cryptography;
using Auth.Application.Configuration;
using Auth.Application.Features.Secrets.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Secrets.GenerateEdgeSecret;

/// <summary>
/// Handler for generating the API Gateway's edge secret (OI-332 PR 2). Spends the step-up confirmation first: nothing
/// touches the secrets file until the approval is proven and consumed. The secret is returned to the caller once and
/// never logged or audited. Refused in PlainText, where the gateway reads it from its own settings and a secret written
/// to the secrets file would change nothing.
/// </summary>
public class GenerateEdgeSecretCommandHandler : IRequestHandler<GenerateEdgeSecretCommand, ErrorOr<string>>
{
    private readonly IDpapiSecretService _secretService;
    private readonly SecretOperationChallengeService _challengeService;
    private readonly IPublisher _publisher;
    private readonly ResolvedSecretStorageMode _storageMode;
    private readonly ILogger<GenerateEdgeSecretCommandHandler> _logger;

    public GenerateEdgeSecretCommandHandler(
        IDpapiSecretService secretService,
        SecretOperationChallengeService challengeService,
        IPublisher publisher,
        ResolvedSecretStorageMode storageMode,
        ILogger<GenerateEdgeSecretCommandHandler> logger)
    {
        _secretService = secretService;
        _challengeService = challengeService;
        _publisher = publisher;
        _storageMode = storageMode;
        _logger = logger;
    }

    public async Task<ErrorOr<string>> Handle(
        GenerateEdgeSecretCommand request,
        CancellationToken cancellationToken)
    {
        // The mode in force, before the approval is spent: in PlainText nothing loads the file this would write.
        if (_storageMode.IsPlainText)
        {
            return SecretErrors.SetNotSupportedInPlainText;
        }

        var approval = await _challengeService.ConsumeAsync(
            request.ChallengeId,
            SecretOperation.GenerateEdgeSecret,
            payloadHash: null,
            request.RequestedBy,
            cancellationToken);

        if (approval.IsError)
        {
            return approval.Errors;
        }

        string secret;
        try
        {
            _logger.LogWarning(
                "Gateway edge secret generation requested by user {UserId}",
                request.RequestedBy);

            secret = await _secretService.GenerateEdgeSecretAsync(cancellationToken);
        }
        catch (CryptographicException ex)
        {
            _logger.LogError(ex, "Failed to generate the gateway edge secret");
            return SecretErrors.KeyGenerationFailed;
        }
        catch (SecretDecryptionException ex)
        {
            _logger.LogError(ex, "Failed to decrypt the secret file during edge secret generation");
            return SecretErrors.DecryptionFailed;
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "Failed to save the secret file during edge secret generation");
            return SecretErrors.FileAccessFailed;
        }

        // The file holds the new value: its audit is published through the one rule for a secret write, which
        // survives the caller leaving and never turns the write into an error (review of #234).
        await _publisher.PublishSecretWriteAuditAsync(
            new SecretOperationExecutedEvent(request.ChallengeId, SecretOperation.GenerateEdgeSecret, request.RequestedBy),
            _logger,
            nameof(SecretOperation.GenerateEdgeSecret),
            request.RequestedBy);

        return secret;
    }
}
