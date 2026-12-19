using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Application.Security;
using Auth.Domain.Errors;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Options;

namespace Auth.Application.Features.Secrets.GetSecretStatus;

/// <summary>
/// Handler for retrieving secret status.
/// </summary>
public class GetSecretStatusQueryHandler : IRequestHandler<GetSecretStatusQuery, ErrorOr<SecretStatusResult>>
{
    private readonly IDpapiSecretService _secretService;
    private readonly ResolvedSecretStorageMode _storageMode;
    private readonly ForwardingKeyInForce _keyInForce;
    private readonly IGatewayProofCounts _proofs;
    private readonly IOptionsSnapshot<GatewaySettings> _gateway;
    private readonly ILogger<GetSecretStatusQueryHandler> _logger;

    public GetSecretStatusQueryHandler(
        IDpapiSecretService secretService,
        ResolvedSecretStorageMode storageMode,
        ForwardingKeyInForce keyInForce,
        IGatewayProofCounts proofs,
        IOptionsSnapshot<GatewaySettings> gateway,
        ILogger<GetSecretStatusQueryHandler> logger)
    {
        _secretService = secretService;
        _storageMode = storageMode;
        _keyInForce = keyInForce;
        _proofs = proofs;
        _gateway = gateway;
        _logger = logger;
    }

    public async Task<ErrorOr<SecretStatusResult>> Handle(
        GetSecretStatusQuery request,
        CancellationToken cancellationToken)
    {
        try
        {
            var status = await _secretService.GetStatusAsync(cancellationToken);

            // The mode the refusals read, so the console offers what the server would refuse disabled.
            status.PlainTextInForce = _storageMode.IsPlainText;
            status.ForwardingKeyRestart = await ForwardingKeyRestartAsync(cancellationToken);
            return status;
        }
        catch (SecretDecryptionException ex)
        {
            _logger.LogError(ex, "Failed to decrypt secret file while retrieving status");
            return SecretErrors.DecryptionFailed;
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "Failed to access secret file while retrieving status");
            return SecretErrors.FileAccessFailed;
        }
    }

    // After a rotation the new key is in the secrets file, and each program reads it only when it starts: the API
    // first, then the gateway right after it (R2-17). Keys are compared by fingerprint, never by value.
    private async Task<ForwardingKeyRestart> ForwardingKeyRestartAsync(CancellationToken cancellationToken)
    {
        // Under PlainText both hosts read the key from their own settings, and the rotation is refused.
        if (_storageMode.IsPlainText)
        {
            return ForwardingKeyRestart.None;
        }

        var inFile = ForwardingKeyInForce.FingerprintOf(
            (await _secretService.LoadSecretsAsync(cancellationToken)).GatewayForwardingKey);
        if (inFile is not null && inFile != _keyInForce.Fingerprint)
        {
            return ForwardingKeyRestart.Api;
        }

        // Then the gateway, whose proofs verify once it runs with the key this API runs with. With no request
        // through it in ten minutes there is nothing to see, and nothing is shown. Where the gateway check is off
        // (Layout A) no gateway sends proofs, so a proof there is a caller's, and it says nothing of a gateway.
        if (!_gateway.Value.ValidationEnabled)
        {
            return ForwardingKeyRestart.None;
        }

        return _proofs.LastTenMinutes().Failed > 0 ? ForwardingKeyRestart.Gateway : ForwardingKeyRestart.None;
    }
}
