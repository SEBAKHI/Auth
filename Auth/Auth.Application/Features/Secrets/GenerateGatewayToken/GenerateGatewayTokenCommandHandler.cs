using System.Security.Cryptography;
using Auth.Application.Configuration;
using Auth.Application.Features.Secrets.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Secrets.GenerateGatewayToken;

/// <summary>
/// Handler for regenerating the gateway token. Spends the step-up confirmation
/// first: nothing touches the secret store until the approval is proven and
/// consumed. Refused in PlainText, where both hosts read the token from their own settings and a token written
/// to the secrets file would change nothing while the answer showed it (review of #234).
/// </summary>
public class GenerateGatewayTokenCommandHandler : IRequestHandler<GenerateGatewayTokenCommand, ErrorOr<string>>
{
    private readonly IDpapiSecretService _secretService;
    private readonly SecretOperationChallengeService _challengeService;
    private readonly IPublisher _publisher;
    private readonly ResolvedSecretStorageMode _storageMode;
    private readonly ILogger<GenerateGatewayTokenCommandHandler> _logger;

    public GenerateGatewayTokenCommandHandler(
        IDpapiSecretService secretService,
        SecretOperationChallengeService challengeService,
        IPublisher publisher,
        ResolvedSecretStorageMode storageMode,
        ILogger<GenerateGatewayTokenCommandHandler> logger)
    {
        _secretService = secretService;
        _challengeService = challengeService;
        _publisher = publisher;
        _storageMode = storageMode;
        _logger = logger;
    }

    public async Task<ErrorOr<string>> Handle(
        GenerateGatewayTokenCommand request,
        CancellationToken cancellationToken)
    {
        // The mode in force, before the approval is spent: in PlainText nothing loads the file this would write.
        if (_storageMode.IsPlainText)
        {
            return SecretErrors.SetNotSupportedInPlainText;
        }

        var approval = await _challengeService.ConsumeAsync(
            request.ChallengeId,
            SecretOperation.GenerateGatewayToken,
            payloadHash: null,
            request.RequestedBy,
            cancellationToken);

        if (approval.IsError)
        {
            return approval.Errors;
        }

        string token;
        try
        {
            _logger.LogWarning(
                "Gateway token regeneration requested by user {UserId}",
                request.RequestedBy);

            token = await _secretService.GenerateGatewayTokenAsync(cancellationToken);
        }
        catch (CryptographicException ex)
        {
            _logger.LogError(ex, "Failed to generate gateway token");
            return SecretErrors.KeyGenerationFailed;
        }
        catch (SecretDecryptionException ex)
        {
            _logger.LogError(ex, "Failed to decrypt secret file during gateway token generation");
            return SecretErrors.DecryptionFailed;
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "Failed to save secret file during gateway token generation");
            return SecretErrors.FileAccessFailed;
        }

        // The file holds the new value: its audit is published through the one rule for a secret write, which
        // survives the caller leaving and never turns the write into an error (review of #234).
        await _publisher.PublishSecretWriteAuditAsync(
            new SecretOperationExecutedEvent(request.ChallengeId, SecretOperation.GenerateGatewayToken, request.RequestedBy),
            _logger,
            nameof(SecretOperation.GenerateGatewayToken),
            request.RequestedBy);

        return token;
    }
}
