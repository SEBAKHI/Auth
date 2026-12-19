using Auth.Application.Configuration;
using Auth.Application.Features.Secrets.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Secrets.SetConnectionString;

/// <summary>
/// Stores the AuthDb connection string in the encrypted secrets file, from where
/// it overrides <c>ConnectionStrings:AuthDb</c> for every configuration layer
/// beneath it — including the environment variables supplied by web.config.
/// </summary>
/// <remarks>
/// The connection string is read once at startup and captured into a singleton
/// connection factory, so the stored value takes effect on the next restart.
/// <para>
/// A value that cannot connect is reported back but <em>not</em> refused outright
/// when <c>ForceSave</c> is set, and that asymmetry is load-bearing. Rotating the
/// database password otherwise has no valid order: change it at the server first
/// and the API loses its database, taking this very endpoint down with it; store
/// the new string first and a mandatory connect test rejects it, because the new
/// password is not live yet. Staging an as-yet-invalid value is therefore a
/// legitimate operation. Typos stay caught, because the operator has to be told
/// the connection failed and confirm regardless.
/// </para>
/// </remarks>
public class SetConnectionStringCommandHandler : IRequestHandler<SetConnectionStringCommand, ErrorOr<Success>>
{
    private const string SecretKey = "ConnectionStrings.AuthDb";

    private readonly IDpapiSecretService _secretService;
    private readonly IConnectionStringProbe _probe;
    private readonly ResolvedSecretStorageMode _storageMode;
    private readonly IPublisher _publisher;
    private readonly ILogger<SetConnectionStringCommandHandler> _logger;

    public SetConnectionStringCommandHandler(
        IDpapiSecretService secretService,
        IConnectionStringProbe probe,
        ResolvedSecretStorageMode storageMode,
        IPublisher publisher,
        ILogger<SetConnectionStringCommandHandler> logger)
    {
        _secretService = secretService;
        _probe = probe;
        _storageMode = storageMode;
        _publisher = publisher;
        _logger = logger;
    }

    public async Task<ErrorOr<Success>> Handle(
        SetConnectionStringCommand request,
        CancellationToken cancellationToken)
    {
        // The mode in force, not the configured one: Development without a certificate runs in PlainText whatever
        // the file configures, and nothing reads a value written to the secrets file then (review of #234).
        if (_storageMode.IsPlainText)
        {
            return SecretErrors.SetNotSupportedInPlainText;
        }

        var probe = await _probe.ProbeAsync(request.Value, cancellationToken);

        // Unparseable text can never start working, so no confirmation makes it
        // acceptable. Storing it would leave the API unable to start with no way
        // back in through this endpoint.
        if (!probe.IsWellFormed)
        {
            return SecretErrors.ConnectionStringMalformed(probe.Detail ?? string.Empty);
        }

        if (!probe.CanConnect && !request.ForceSave)
        {
            return SecretErrors.ConnectionStringUnreachable(probe.Detail ?? string.Empty);
        }

        try
        {
            await _secretService.SetSecretAsync(SecretKey, request.Value, cancellationToken);

            if (probe.CanConnect)
            {
                _logger.LogInformation(
                    "AuthDb connection string stored in the encrypted secrets file by user {UserId}. " +
                    "It takes effect on the next API restart.",
                    request.RequestedBy);
            }
            else
            {
                _logger.LogWarning(
                    "AuthDb connection string stored in the encrypted secrets file by user {UserId} " +
                    "even though no connection could be opened with it. After the next restart the process " +
                    "will still start, but every database-backed request will fail — sign-in included — " +
                    "until the database accepts this string. Recover with " +
                    "AUTH_IGNORE_SECRET_CONNECTIONSTRING=true.",
                    request.RequestedBy);
            }

            await _publisher.PublishSecretWriteAuditAsync(
                new SecretValueChangedEvent(SecretKey, request.RequestedBy), _logger, SecretKey, request.RequestedBy);

            return Result.Success;
        }
        catch (SecretDecryptionException ex)
        {
            _logger.LogError(ex, "Failed to decrypt secret file while storing the AuthDb connection string");
            return SecretErrors.DecryptionFailed;
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "Failed to save secret file while storing the AuthDb connection string");
            return SecretErrors.FileAccessFailed;
        }
    }
}
