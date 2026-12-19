using Auth.Application.Configuration;
using Auth.Application.Features.Secrets.GenerateGatewayToken;
using Auth.Application.Features.Secrets.GoogleClientSecret;
using Auth.Application.Features.Secrets.ImportGatewayToken;
using Auth.Application.Features.Secrets.ImportHmacKey;
using Auth.Application.Features.Secrets.ImportRsaKey;
using Auth.Application.Features.Secrets.RequestSecretOperationChallenge;
using Auth.Application.Features.Secrets.SetConnectionString;
using Auth.Application.Features.Secrets.SetSmtpPassword;
using Auth.Application.Features.Secrets.TurnstileSecret;
using Auth.Application.Interfaces;
using Auth.Application.Notifications;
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

    /// <summary>
    /// Review of #234 (R2-32, R2-33): the four set handlers, the gateway token's generation and its confirmation refuse on
    /// the mode in force too, before any value is written or any code is mailed; and the signing key's generated stage
    /// has no keyring there (<c>Secret.KeyringUnavailable</c>), so the console disables both Generate items. Deliberate
    /// breaks: one set handler back on the configured mode; the gateway token's generation allowed in PlainText; red.
    /// </summary>
    [Fact]
    public async Task EachSet_AndTheGatewayTokensGeneration_RefuseOnPlainTextInForce_WhileACertificateIsConfigured()
    {
        using var plain = new KeyringTestHarness(plainText: true);
        using var services = new ServiceCollection()
            .Configure<SecretManagementSettings>(settings => settings.StorageMode = "Certificate")
            .AddSingleton(new ResolvedSecretStorageMode("PlainText", IsPlainText: true))
            .AddSingleton(plain.Service)
            .AddSingleton(plain.SigningService)
            .AddSingleton(plain.Challenges.Service)
            .AddSingleton(plain.Approvals)
            .AddSingleton<IDpapiSecretService>(plain.Secrets)
            .AddSingleton(plain.Publisher.Object)
            .AddSingleton(new Mock<IConnectionStringProbe>().Object)
            .AddSingleton(new Mock<IEnvironmentInfo>().Object)
            .AddLogging()
            .BuildServiceProvider();
        T Built<T>() => ActivatorUtilities.CreateInstance<T>(services);
        var before = await plain.Secrets.LoadSecretsAsync(CancellationToken.None);

        IErrorOr[] refused =
        [
            await Built<SetSmtpPasswordCommandHandler>().Handle(
                new SetSmtpPasswordCommand("a password", plain.Admin), CancellationToken.None),
            await Built<SetConnectionStringCommandHandler>().Handle(
                new SetConnectionStringCommand("Server=example;Database=Auth", ForceSave: true, plain.Admin), CancellationToken.None),
            await Built<GoogleClientSecretCommandHandler>().Handle(
                new SetGoogleClientSecretCommand("a client secret", plain.Admin), CancellationToken.None),
            await Built<GoogleClientSecretCommandHandler>().Handle(
                new ClearGoogleClientSecretCommand(plain.Admin), CancellationToken.None),
            await Built<TurnstileSecretCommandHandler>().Handle(
                new SetTurnstileSecretCommand("a turnstile secret", plain.Admin), CancellationToken.None),
            await Built<TurnstileSecretCommandHandler>().Handle(
                new ClearTurnstileSecretCommand(plain.Admin), CancellationToken.None),
            await Built<GenerateGatewayTokenCommandHandler>().Handle(
                new GenerateGatewayTokenCommand(Guid.NewGuid(), plain.Admin), CancellationToken.None),
            await Built<RequestSecretOperationChallengeCommandHandler>().Handle(
                new RequestSecretOperationChallengeCommand(SecretOperation.GenerateGatewayToken, null, plain.Admin, null),
                CancellationToken.None),
        ];
        var stage = await Built<RequestSecretOperationChallengeCommandHandler>().Handle(
            new RequestSecretOperationChallengeCommand(
                SecretOperation.GenerateRsaKey, null, plain.Admin, null, KeyringAction.Stage),
            CancellationToken.None);

        refused.Should().AllSatisfy(answer =>
        {
            answer.IsError.Should().BeTrue();
            answer.Errors![0].Code.Should().Be(SecretErrors.SetNotSupportedInPlainText.Code);
        });
        stage.IsError.Should().BeTrue();
        stage.FirstError.Code.Should().Be("Secret.KeyringUnavailable", "the signing key has no keyring in PlainText");
        var after = await plain.Secrets.LoadSecretsAsync(CancellationToken.None);
        after.GatewayToken.Should().Be(before.GatewayToken, "nothing was written to a file nothing reads");
        after.SmtpPassword.Should().Be(before.SmtpPassword);
        plain.Challenges.NotificationService.Verify(
            s => s.SendAsync(It.IsAny<NotificationRequest>(), It.IsAny<CancellationToken>()), Times.Never,
            "no code is mailed for an operation that cannot run");
    }
}
