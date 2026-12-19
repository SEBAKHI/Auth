using System.Security.Cryptography;
using Auth.Application.Configuration;
using Auth.Application.Features.Secrets.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Secrets.GenerateForwardingKey;

/// <summary>
/// Handler for regenerating the API Gateway's forwarding key (OI-332). Spends the step-up confirmation first:
/// nothing touches the secrets file until the approval is proven and consumed. The key never passes through
/// here: the secret service writes it and returns nothing. Refused in PlainText, where both hosts read the key from
/// their own settings and a key written to the secrets file would change nothing.
/// </summary>
public class GenerateForwardingKeyCommandHandler : IRequestHandler<GenerateForwardingKeyCommand, ErrorOr<Success>>
{
    private readonly IDpapiSecretService _secretService;
    private readonly SecretOperationChallengeService _challengeService;
    private readonly IPublisher _publisher;
    private readonly ResolvedSecretStorageMode _storageMode;
    private readonly ILogger<GenerateForwardingKeyCommandHandler> _logger;

    public GenerateForwardingKeyCommandHandler(
        IDpapiSecretService secretService,
        SecretOperationChallengeService challengeService,
        IPublisher publisher,
        ResolvedSecretStorageMode storageMode,
        ILogger<GenerateForwardingKeyCommandHandler> logger)
    {
        _secretService = secretService;
        _challengeService = challengeService;
        _publisher = publisher;
        _storageMode = storageMode;
        _logger = logger;
    }

    public async Task<ErrorOr<Success>> Handle(
        GenerateForwardingKeyCommand request,
        CancellationToken cancellationToken)
    {
        // The mode in force, before the approval is spent: in PlainText nothing loads the file this would write.
        if (_storageMode.IsPlainText)
        {
            return SecretErrors.SetNotSupportedInPlainText;
        }

        var approval = await _challengeService.ConsumeAsync(
            request.ChallengeId,
            SecretOperation.GenerateForwardingKey,
            payloadHash: null,
            request.RequestedBy,
            cancellationToken);

        if (approval.IsError)
        {
            return approval.Errors;
        }

        try
        {
            _logger.LogWarning(
                "Gateway forwarding key regeneration requested by user {UserId}",
                request.RequestedBy);

            await _secretService.GenerateForwardingKeyAsync(cancellationToken);
        }
        catch (CryptographicException ex)
        {
            _logger.LogError(ex, "Failed to generate the gateway forwarding key");
            return SecretErrors.KeyGenerationFailed;
        }
        catch (SecretDecryptionException ex)
        {
            _logger.LogError(ex, "Failed to decrypt the secret file during forwarding key generation");
            return SecretErrors.DecryptionFailed;
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "Failed to save the secret file during forwarding key generation");
            return SecretErrors.FileAccessFailed;
        }

        // The file holds the new value: its audit is published through the one rule for a secret write, which
        // survives the caller leaving and never turns the write into an error (review of #234).
        await _publisher.PublishSecretWriteAuditAsync(
            new SecretOperationExecutedEvent(request.ChallengeId, SecretOperation.GenerateForwardingKey, request.RequestedBy),
            _logger,
            nameof(SecretOperation.GenerateForwardingKey),
            request.RequestedBy);

        return Result.Success;
    }
}
