using Auth.Application.Configuration;
using Auth.Application.Features.Secrets.Common;
using Auth.Application.Features.Secrets.GenerateGatewayToken;
using Auth.Application.Features.Secrets.GoogleClientSecret;
using Auth.Application.Features.Secrets.ImportGatewayToken;
using Auth.Application.Features.Secrets.SetConnectionString;
using Auth.Application.Features.Secrets.SetSmtpPassword;
using Auth.Application.Features.Secrets.TurnstileSecret;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.SecretManagement;

/// <summary>
/// Review of #234 (R2-38): a secret write's audit survives the caller leaving. Each handler that writes a secret
/// publishes its audit event after the write with a token that cannot be cancelled, as the forwarding key's and the
/// edge secret's do, so a request aborted right after the write still leaves the audit row of a secret that did
/// change. Here the request's token is cancelled by the write itself. Deliberate break: one handler back on the
/// request's token; red.
/// </summary>
public sealed class SecretWriteAuditTests
{
    private static readonly ResolvedSecretStorageMode Certificate = new("Certificate", IsPlainText: false);

    public static TheoryData<string> TheSixWrites =>
    [
        "GenerateGatewayToken",
        "ImportGatewayToken",
        "SetSmtpPassword",
        "SetConnectionString",
        "SetGoogleClientSecret",
        "SetTurnstileSecret",
    ];

    [Theory]
    [MemberData(nameof(TheSixWrites))]
    public async Task TheAudit_IsPublishedAfterTheWrite_WithATokenThatCannotBeCancelled(string write)
    {
        using var request = new CancellationTokenSource();
        var admin = Guid.NewGuid();
        var secrets = new Mock<IDpapiSecretService>();
        var publisher = new Mock<IPublisher>();
        var challenges = new SecretChallengeTestContext();
        var challengeId = Guid.NewGuid();
        const string token = "an-imported-gateway-token-0123456789";

        // The caller leaves the moment the secret is written.
        void Leave() => request.Cancel();
        secrets.Setup(s => s.GenerateGatewayTokenAsync(It.IsAny<CancellationToken>()))
            .Callback(Leave).ReturnsAsync("a-generated-gateway-token");
        secrets.Setup(s => s.ImportGatewayTokenAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(Leave).Returns(Task.CompletedTask);
        secrets.Setup(s => s.SetSecretAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(Leave).Returns(Task.CompletedTask);
        secrets.Setup(s => s.UpdateAsync(
                It.IsAny<Func<SecretConfiguration, ErrorOr<Success>>>(),
                It.IsAny<bool>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<Action<Success>?>()))
            .Callback(Leave).ReturnsAsync(Result.Success);
        var probe = new Mock<IConnectionStringProbe>();
        probe.Setup(p => p.ProbeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ConnectionProbeResult(true, true, null));

        IErrorOr result = write switch
        {
            "GenerateGatewayToken" => await new GenerateGatewayTokenCommandHandler(
                    secrets.Object, Approved(challenges, challengeId, SecretOperation.GenerateGatewayToken, admin),
                    publisher.Object, Certificate, NullLogger<GenerateGatewayTokenCommandHandler>.Instance)
                .Handle(new GenerateGatewayTokenCommand(challengeId, admin), request.Token),
            "ImportGatewayToken" => await new ImportGatewayTokenCommandHandler(
                    secrets.Object,
                    Approved(challenges, challengeId, SecretOperation.ImportGatewayToken, admin, SecretPayloadDigest.Compute(token)),
                    Certificate, publisher.Object, NullLogger<ImportGatewayTokenCommandHandler>.Instance)
                .Handle(new ImportGatewayTokenCommand(token, challengeId, admin), request.Token),
            "SetSmtpPassword" => await new SetSmtpPasswordCommandHandler(
                    secrets.Object, Certificate, publisher.Object, NullLogger<SetSmtpPasswordCommandHandler>.Instance)
                .Handle(new SetSmtpPasswordCommand("a password", admin), request.Token),
            "SetConnectionString" => await new SetConnectionStringCommandHandler(
                    secrets.Object, probe.Object, Certificate, publisher.Object,
                    NullLogger<SetConnectionStringCommandHandler>.Instance)
                .Handle(new SetConnectionStringCommand("Server=example;Database=Auth", false, admin), request.Token),
            "SetGoogleClientSecret" => await new GoogleClientSecretCommandHandler(
                    secrets.Object, Certificate, publisher.Object, NullLogger<GoogleClientSecretCommandHandler>.Instance)
                .Handle(new SetGoogleClientSecretCommand("a client secret", admin), request.Token),
            "SetTurnstileSecret" => await new TurnstileSecretCommandHandler(
                    secrets.Object, Certificate, new Mock<IEnvironmentInfo>().Object, publisher.Object,
                    NullLogger<TurnstileSecretCommandHandler>.Instance)
                .Handle(new SetTurnstileSecretCommand("a turnstile secret", admin), request.Token),
            _ => throw new ArgumentOutOfRangeException(nameof(write), write, null),
        };

        result.IsError.Should().BeFalse(write);
        request.IsCancellationRequested.Should().BeTrue("the caller left after the write");
        var published = publisher.Invocations.Where(call => call.Method.Name == nameof(IPublisher.Publish)).ToList();
        published.Should().ContainSingle("{0} records its write once", write);
        ((CancellationToken)published[0].Arguments[1]).CanBeCanceled.Should().BeFalse(
            "the audit of a secret that changed is not lost when its caller leaves");
    }

    private static SecretOperationChallengeService Approved(
        SecretChallengeTestContext challenges, Guid challengeId, SecretOperation operation, Guid admin, string? payloadHash = null)
    {
        challenges.WithApproval(challengeId, operation, admin, payloadHash);
        return challenges.Service;
    }
}
