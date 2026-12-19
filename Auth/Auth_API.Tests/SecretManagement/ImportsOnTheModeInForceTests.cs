using Auth.Application.Configuration;
using Auth.Application.Features.Secrets.ImportGatewayToken;
using Auth.Application.Features.Secrets.ImportHmacKey;
using Auth.Application.Features.Secrets.ImportRsaKey;
using Auth.Application.Features.Secrets.RequestSecretOperationChallenge;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using ErrorOr;
using Microsoft.Extensions.DependencyInjection;

namespace Auth_API.Tests.SecretManagement;

/// <summary>
/// Review of #234 (R2-20): the three imports and the confirmation's import check refuse on the storage mode in force
/// (<see cref="ResolvedSecretStorageMode"/>), as the forwarding key's rotation does (R2-6). Each is built from a
/// container that configures a certificate while the process runs in PlainText, as Development without one does,
/// the way the API's container builds them, and each answers ImportNotSupportedInPlainText before any key is read.
/// Deliberate break: one handler refusing on another mode; red.
/// </summary>
public sealed class ImportsOnTheModeInForceTests : IDisposable
{
    private readonly KeyringTestHarness _keyring = new();

    public void Dispose() => _keyring.Dispose();

    [Fact]
    public async Task EachImport_RefusesOnPlainTextInForce_WhileACertificateIsConfigured()
    {
        using var services = new ServiceCollection()
            .Configure<SecretManagementSettings>(settings => settings.StorageMode = "Certificate")
            .AddSingleton(new ResolvedSecretStorageMode("PlainText", IsPlainText: true))
            .AddSingleton(_keyring.Service)
            .AddSingleton(_keyring.SigningService)
            .AddSingleton(_keyring.Challenges.Service)
            .AddSingleton(_keyring.Approvals)
            .AddSingleton<IDpapiSecretService>(_keyring.Secrets)
            .AddSingleton(_keyring.Publisher.Object)
            .AddLogging()
            .BuildServiceProvider();
        T Built<T>() => ActivatorUtilities.CreateInstance<T>(services);
        var noChallenge = Guid.NewGuid();

        IErrorOr[] answers =
        [
            await Built<ImportRsaKeyCommandHandler>().Handle(
                new ImportRsaKeyCommand("a key", noChallenge, _keyring.Admin), CancellationToken.None),
            await Built<ImportHmacKeyCommandHandler>().Handle(
                new ImportHmacKeyCommand("a key", noChallenge, _keyring.Admin), CancellationToken.None),
            await Built<ImportGatewayTokenCommandHandler>().Handle(
                new ImportGatewayTokenCommand("a token", noChallenge, _keyring.Admin), CancellationToken.None),
            await Built<RequestSecretOperationChallengeCommandHandler>().Handle(
                new RequestSecretOperationChallengeCommand(SecretOperation.ImportGatewayToken, "a token", _keyring.Admin, null),
                CancellationToken.None),
        ];

        answers.Should().AllSatisfy(answer =>
        {
            answer.IsError.Should().BeTrue();
            answer.Errors![0].Code.Should().Be(SecretErrors.ImportNotSupportedInPlainText.Code);
        });
    }
}
