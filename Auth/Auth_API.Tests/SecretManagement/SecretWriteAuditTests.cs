using Auth.Application.Configuration;
using Auth.Application.Features.Secrets.Common;
using Auth.Application.Features.Secrets.GenerateEdgeSecret;
using Auth.Application.Features.Secrets.GenerateForwardingKey;
using Auth.Application.Features.Secrets.GenerateGatewayToken;
using Auth.Application.Features.Secrets.GoogleClientSecret;
using Auth.Application.Features.Secrets.ImportGatewayToken;
using Auth.Application.Features.Secrets.SetConnectionString;
using Auth.Application.Features.Secrets.SetSmtpPassword;
using Auth.Application.Features.Secrets.TurnstileSecret;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.SecretManagement;

/// <summary>
/// Review of #234 (R2-38, R2-40): one rule for the audit of a secret write (<see cref="SecretWriteAudit"/>), for the
/// eight handlers that write a secret. The event is published after the write with a token that cannot be cancelled,
/// so a request aborted right after the write still leaves the audit row of a secret that did change; and a failure to
/// record it is logged at Error, naming what changed, while the write still succeeds, so a value shown only once (the
/// gateway token, the edge secret) is still returned. Deliberate breaks: one handler back on the request's token; one
/// handler's publish outside the helper; red.
/// </summary>
public sealed class SecretWriteAuditTests
{
    private static readonly ResolvedSecretStorageMode Certificate = new("Certificate", IsPlainText: false);
    private const string ImportedToken = "an-imported-gateway-token-0123456789";

    /// <summary>A publisher that records the token of each publish, and can fail as an unreachable audit store does.</summary>
    private sealed class RecordingPublisher(bool fails) : IPublisher
    {
        public List<CancellationToken> Tokens { get; } = [];

        public Task Publish(object notification, CancellationToken cancellationToken = default) =>
            Record(cancellationToken);

        public Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
            where TNotification : INotification =>
            Record(cancellationToken);

        private Task Record(CancellationToken cancellationToken)
        {
            Tokens.Add(cancellationToken);
            return fails ? Task.FromException(new InvalidOperationException("the audit store is unreachable")) : Task.CompletedTask;
        }
    }

    public static TheoryData<string> TheEightWrites =>
    [
        "GenerateGatewayToken",
        "ImportGatewayToken",
        "GenerateForwardingKey",
        "GenerateEdgeSecret",
        "SetSmtpPassword",
        "SetConnectionString",
        "SetGoogleClientSecret",
        "SetTurnstileSecret",
    ];

    /// <summary>One write, its caller leaving the moment the secret is written.</summary>
    private static async Task<(IErrorOr Result, string? Shown, IReadOnlyCollection<CapturedLogEntry> Log)> Write(
        string write, IPublisher publisher, CancellationTokenSource request)
    {
        var admin = Guid.NewGuid();
        var secrets = new Mock<IDpapiSecretService>();
        var challenges = new SecretChallengeTestContext();
        var challengeId = Guid.NewGuid();

        void Leave() => request.Cancel();
        secrets.Setup(s => s.GenerateGatewayTokenAsync(It.IsAny<CancellationToken>()))
            .Callback(Leave).ReturnsAsync("a-generated-gateway-token");
        secrets.Setup(s => s.ImportGatewayTokenAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(Leave).Returns(Task.CompletedTask);
        secrets.Setup(s => s.GenerateForwardingKeyAsync(It.IsAny<CancellationToken>()))
            .Callback(Leave).Returns(Task.CompletedTask);
        secrets.Setup(s => s.GenerateEdgeSecretAsync(It.IsAny<CancellationToken>()))
            .Callback(Leave).ReturnsAsync("a-generated-edge-secret-0123456789abcdefgh");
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

        SecretOperationChallengeService Approved(SecretOperation operation, string? payloadHash = null)
        {
            challenges.WithApproval(challengeId, operation, admin, payloadHash);
            return challenges.Service;
        }

        switch (write)
        {
            case "GenerateGatewayToken":
            {
                var log = new CapturingLogger<GenerateGatewayTokenCommandHandler>();
                var result = await new GenerateGatewayTokenCommandHandler(
                        secrets.Object, Approved(SecretOperation.GenerateGatewayToken), publisher, Certificate, log)
                    .Handle(new GenerateGatewayTokenCommand(challengeId, admin), request.Token);
                return (result, result.IsError ? null : result.Value, log.Entries);
            }
            case "ImportGatewayToken":
            {
                var log = new CapturingLogger<ImportGatewayTokenCommandHandler>();
                var result = await new ImportGatewayTokenCommandHandler(
                        secrets.Object,
                        Approved(SecretOperation.ImportGatewayToken, SecretPayloadDigest.Compute(ImportedToken)),
                        Certificate, publisher, log)
                    .Handle(new ImportGatewayTokenCommand(ImportedToken, challengeId, admin), request.Token);
                return (result, null, log.Entries);
            }
            case "GenerateForwardingKey":
            {
                var log = new CapturingLogger<GenerateForwardingKeyCommandHandler>();
                var result = await new GenerateForwardingKeyCommandHandler(
                        secrets.Object, Approved(SecretOperation.GenerateForwardingKey), publisher, Certificate, log)
                    .Handle(new GenerateForwardingKeyCommand(challengeId, admin), request.Token);
                return (result, null, log.Entries);
            }
            case "GenerateEdgeSecret":
            {
                var log = new CapturingLogger<GenerateEdgeSecretCommandHandler>();
                var result = await new GenerateEdgeSecretCommandHandler(
                        secrets.Object, Approved(SecretOperation.GenerateEdgeSecret), publisher, Certificate, log)
                    .Handle(new GenerateEdgeSecretCommand(challengeId, admin), request.Token);
                return (result, result.IsError ? null : result.Value, log.Entries);
            }
            case "SetSmtpPassword":
            {
                var log = new CapturingLogger<SetSmtpPasswordCommandHandler>();
                var result = await new SetSmtpPasswordCommandHandler(secrets.Object, Certificate, publisher, log)
                    .Handle(new SetSmtpPasswordCommand("a password", admin), request.Token);
                return (result, null, log.Entries);
            }
            case "SetConnectionString":
            {
                var log = new CapturingLogger<SetConnectionStringCommandHandler>();
                var result = await new SetConnectionStringCommandHandler(secrets.Object, probe.Object, Certificate, publisher, log)
                    .Handle(new SetConnectionStringCommand("Server=example;Database=Auth", false, admin), request.Token);
                return (result, null, log.Entries);
            }
            case "SetGoogleClientSecret":
            {
                var log = new CapturingLogger<GoogleClientSecretCommandHandler>();
                var result = await new GoogleClientSecretCommandHandler(secrets.Object, Certificate, publisher, log)
                    .Handle(new SetGoogleClientSecretCommand("a client secret", admin), request.Token);
                return (result, null, log.Entries);
            }
            case "SetTurnstileSecret":
            {
                var log = new CapturingLogger<TurnstileSecretCommandHandler>();
                var result = await new TurnstileSecretCommandHandler(
                        secrets.Object, Certificate, new Mock<IEnvironmentInfo>().Object, publisher, log)
                    .Handle(new SetTurnstileSecretCommand("a turnstile secret", admin), request.Token);
                return (result, null, log.Entries);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(write), write, null);
        }
    }

    [Theory]
    [MemberData(nameof(TheEightWrites))]
    public async Task TheAudit_IsPublishedAfterTheWrite_WithATokenThatCannotBeCancelled(string write)
    {
        using var request = new CancellationTokenSource();
        var publisher = new RecordingPublisher(fails: false);

        var (result, _, _) = await Write(write, publisher, request);

        result.IsError.Should().BeFalse(write);
        request.IsCancellationRequested.Should().BeTrue("the caller left after the write");
        publisher.Tokens.Should().ContainSingle("{0} records its write once", write)
            .Which.CanBeCanceled.Should().BeFalse("the audit of a secret that changed is not lost when its caller leaves");
    }

    [Theory]
    [MemberData(nameof(TheEightWrites))]
    public async Task AnAuditThatFails_IsLoggedAtError_AndTheWriteStillSucceeds(string write)
    {
        using var request = new CancellationTokenSource();
        var publisher = new RecordingPublisher(fails: true);

        var (result, shown, log) = await Write(write, publisher, request);

        result.IsError.Should().BeFalse("{0} wrote its secret, whatever became of the audit", write);
        if (write is "GenerateGatewayToken" or "GenerateEdgeSecret")
        {
            shown.Should().NotBeNullOrEmpty("a value shown only once is still returned");
        }

        log.Should().Contain(entry =>
            entry.Level == LogLevel.Error
            && entry.Message.Contains("its audit row could not be written", StringComparison.Ordinal)
            && entry.Exception is InvalidOperationException,
            "the log line is then the record of the change");
    }
}
