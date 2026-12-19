using System.Reflection;
using System.Security.Claims;
using Auth.Application.Configuration;
using Auth.Application.Features.Secrets.Common;
using Auth.Application.Features.Secrets.GenerateEdgeSecret;
using Auth.Application.Features.Secrets.GenerateGatewayToken;
using Auth.Application.Features.Secrets.RequestSecretOperationChallenge;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.ReadModels.Secrets;
using Auth.Infrastructure.Security;
using Auth.Shared.Configuration;
using Auth.Shared.Http;
using Auth_API.Authorization;
using Auth_API.Modules.Administration.Contracts;
using Auth_API.Modules.Administration.Controllers;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Auth_API.Tests.SecretManagement;

/// <summary>
/// T2-14 of OI-332 PR 2 (decided 2026-12-19, R2-23): the console generates the API Gateway's edge secret, the value a
/// proxy in front of the gateway adds to every request. Behind the step-up (challenge, then code), the secrets file
/// gets a new secret and the answer carries it, this once, for the proxy's rule; the existing
/// <c>secrets.operation.executed</c> records the operation and never the value; the status says whether the secret is
/// there without its value; the impact signs nobody out and asks for the gateway's restart alone. Refused where
/// PlainText is in force. The table's constraint accepts the operation (<c>ForwardingKeyRotationTests</c>).
/// Deliberate break: generation posting to another operation; red.
/// </summary>
public sealed class EdgeSecretGenerationTests : IDisposable
{
    private static readonly DateTime ApprovalExpiry = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    private readonly KeyringTestHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    private static GenerateEdgeSecretCommandHandler HandlerOver(KeyringTestHarness harness) => new(
        harness.Secrets,
        harness.Challenges.Service,
        harness.Publisher.Object,
        harness.StorageMode,
        NullLogger<GenerateEdgeSecretCommandHandler>.Instance);

    private async Task<string?> SecretInTheFileAsync() =>
        (await _harness.Secrets.LoadSecretsAsync(CancellationToken.None)).GatewayEdgeSecret;

    [Fact]
    public async Task WithApproval_TheFileHoldsANewSecret_TheAnswerIsThatSecret_AndTheOperationIsAudited()
    {
        (await SecretInTheFileAsync()).Should().BeNull("a start never generates it: it is needed only behind a proxy");
        var challengeId = Guid.NewGuid();
        _harness.Challenges.WithApproval(challengeId, SecretOperation.GenerateEdgeSecret, _harness.Admin);
        // A live token: the audit must not take the caller's, which a client that has gone cancels.
        using var request = new CancellationTokenSource();

        var result = await HandlerOver(_harness).Handle(
            new GenerateEdgeSecretCommand(challengeId, _harness.Admin), request.Token);

        result.IsError.Should().BeFalse(string.Join("; ", result.ErrorsOrEmptyList.Select(e => e.Code)));
        result.Value.Should().Be(await SecretInTheFileAsync(), "the value shown is the one the gateway will read");
        result.Value.Should().MatchRegex("^[A-Za-z0-9_-]{43}$", "32 random bytes in base64url, as a header carries them");
        EdgeProof.FromSecret(result.Value).Should().NotBeNull("the new secret starts the gateway under TrustedProxies");
        _harness.Publisher.Verify(
            p => p.Publish(
                It.Is<SecretOperationExecutedEvent>(e =>
                    e.ChallengeId == challengeId
                    && e.Operation == SecretOperation.GenerateEdgeSecret
                    && e.ExecutedBy == _harness.Admin
                    && e.Action == null),
                CancellationToken.None),
            Times.Once,
            "secrets.operation.executed records it, even if the caller has gone once the file is written");
    }

    [Fact]
    public async Task EachGeneration_ReplacesTheSecret()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        _harness.Challenges.WithApproval(first, SecretOperation.GenerateEdgeSecret, _harness.Admin);
        _harness.Challenges.WithApproval(second, SecretOperation.GenerateEdgeSecret, _harness.Admin);

        var one = await HandlerOver(_harness).Handle(new GenerateEdgeSecretCommand(first, _harness.Admin), CancellationToken.None);
        var two = await HandlerOver(_harness).Handle(new GenerateEdgeSecretCommand(second, _harness.Admin), CancellationToken.None);

        two.Value.Should().NotBe(one.Value);
        (await SecretInTheFileAsync()).Should().Be(two.Value);
    }

    [Fact]
    public async Task WithoutApproval_NothingIsWritten_AndNothingIsAudited()
    {
        var result = await HandlerOver(_harness).Handle(
            new GenerateEdgeSecretCommand(Guid.NewGuid(), _harness.Admin), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("Secret.ChallengeNotApproved");
        (await SecretInTheFileAsync()).Should().BeNull();
        _harness.Publisher.Verify(
            p => p.Publish(It.IsAny<SecretOperationExecutedEvent>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(SecretOperation.GenerateForwardingKey)]
    [InlineData(SecretOperation.GenerateGatewayToken)]
    public async Task AnApprovalForAnotherOperation_CannotGenerateTheEdgeSecret(SecretOperation another)
    {
        var challengeId = Guid.NewGuid();
        _harness.Challenges.WithApproval(challengeId, another, _harness.Admin);

        var result = await HandlerOver(_harness).Handle(
            new GenerateEdgeSecretCommand(challengeId, _harness.Admin), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("Secret.ChallengeNotApproved");
        (await SecretInTheFileAsync()).Should().BeNull();
    }

    /// <summary>
    /// In PlainText the gateway reads the secret from its own settings, so a secret written to the secrets file would
    /// change nothing while the audit said it was executed. Refused on the mode in force, before the approval is spent,
    /// and already when the confirmation is asked for, as the forwarding key's rotation is (R2-10).
    /// </summary>
    [Fact]
    public async Task InPlainText_TheGenerationIsRefused_AndNoCodeIsMailed()
    {
        using var plain = new KeyringTestHarness(plainText: true);
        var challengeId = Guid.NewGuid();
        plain.Challenges.WithApproval(challengeId, SecretOperation.GenerateEdgeSecret, plain.Admin);

        var result = await HandlerOver(plain).Handle(
            new GenerateEdgeSecretCommand(challengeId, plain.Admin), CancellationToken.None);
        var asked = await new RequestSecretOperationChallengeCommandHandler(
                plain.Challenges.Service,
                plain.Approvals,
                new ResolvedSecretStorageMode("PlainText", IsPlainText: true),
                plain.Publisher.Object,
                NullLogger<RequestSecretOperationChallengeCommandHandler>.Instance)
            .Handle(
                new RequestSecretOperationChallengeCommand(SecretOperation.GenerateEdgeSecret, null, plain.Admin, null),
                CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(SecretErrors.SetNotSupportedInPlainText.Code);
        (await plain.Secrets.LoadSecretsAsync(CancellationToken.None)).GatewayEdgeSecret.Should().BeNull();
        plain.Publisher.Verify(
            p => p.Publish(It.IsAny<SecretOperationExecutedEvent>(), It.IsAny<CancellationToken>()), Times.Never);
        asked.IsError.Should().BeTrue();
        asked.FirstError.Code.Should().Be(SecretErrors.SetNotSupportedInPlainText.Code, "no code is mailed for an operation that cannot run");
    }

    [Fact]
    public void AChallenge_ForTheGeneration_NeedsNoValue_AndTakesNoKeyringAction()
    {
        var validator = new RequestSecretOperationChallengeCommandValidator();

        validator.Validate(new RequestSecretOperationChallengeCommand(
                SecretOperation.GenerateEdgeSecret, Value: null, _harness.Admin, IpAddress: null))
            .IsValid.Should().BeTrue();
        validator.Validate(new RequestSecretOperationChallengeCommand(
                SecretOperation.GenerateEdgeSecret, Value: null, _harness.Admin, IpAddress: null,
                Action: KeyringAction.Promote))
            .IsValid.Should().BeFalse("a keyring action is confirmed by its own ring's operation only");
    }

    [Fact]
    public async Task TheEndpoint_AnswersWithTheSecret_BehindSecretsManage()
    {
        var sender = new Mock<ISender>();
        var admin = Guid.NewGuid();
        var challengeId = Guid.NewGuid();
        sender
            .Setup(s => s.Send(It.IsAny<GenerateEdgeSecretCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<string>)"the-generated-edge-secret");
        var controller = new SecretsController(sender.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", admin.ToString())], "test"))
                }
            }
        };

        var answer = await controller.GenerateEdgeSecret(
            new ConfirmedSecretOperationRequest { ChallengeId = challengeId }, CancellationToken.None);

        answer.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeEquivalentTo(
            new EdgeSecretGenerationResponse { Secret = "the-generated-edge-secret" }, "the value, once, and nothing around it");
        sender.Verify(
            s => s.Send(
                It.Is<GenerateEdgeSecretCommand>(c => c.ChallengeId == challengeId && c.RequestedBy == admin),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "the confirmation and the administrator it belongs to reach the generation");
        var method = typeof(SecretsController).GetMethod(nameof(SecretsController.GenerateEdgeSecret))!;
        method.GetCustomAttribute<RequirePermissionAttribute>()!.Permission.Should().Be(PermissionCodes.Secrets.Manage);
        method.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>()
            .Should().ContainSingle(attribute => attribute.HttpMethods.Contains("POST") && attribute.Template == "generate/edge-secret");
        method.GetCustomAttributes<ProducesResponseTypeAttribute>().Select(attribute => attribute.StatusCode)
            .Should().Contain(StatusCodes.Status409Conflict, "the refusal in PlainText is declared, so the console's types carry it");
    }

    private static SecretsController ControllerOver(Mock<ISender> sender) => new(sender.Object)
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                // The gateway token's answer carries a localized message: no localizer, its fallback.
                RequestServices = new ServiceCollection().BuildServiceProvider(),
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", Guid.NewGuid().ToString())], "test"))
            }
        }
    };

    /// <summary>
    /// Review of #234 (R2-28): an answer that carries a secret tells every cache not to keep it, as an API key's does
    /// (OI-128 PR B): the edge secret's and the gateway token's. Deliberate break: one header removed; red.
    /// </summary>
    [Fact]
    public async Task BothAnswersThatCarryASecret_TellEveryCacheNotToKeepThem()
    {
        var sender = new Mock<ISender>();
        sender
            .Setup(s => s.Send(It.IsAny<GenerateEdgeSecretCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<string>)"the-generated-edge-secret");
        sender
            .Setup(s => s.Send(It.IsAny<GenerateGatewayTokenCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<string>)"the-generated-gateway-token");
        var edge = ControllerOver(sender);
        var token = ControllerOver(sender);

        await edge.GenerateEdgeSecret(new ConfirmedSecretOperationRequest { ChallengeId = Guid.NewGuid() }, CancellationToken.None);
        await token.GenerateGatewayToken(new ConfirmedSecretOperationRequest { ChallengeId = Guid.NewGuid() }, CancellationToken.None);

        edge.Response.Headers.CacheControl.ToString().Should().Be("no-store");
        token.Response.Headers.CacheControl.ToString().Should().Be("no-store");
    }

    [Fact]
    public async Task TheStatus_SaysWhetherTheSecretIsThere_AndNeverItsValue()
    {
        var missing = await _harness.Secrets.GetStatusAsync(CancellationToken.None);
        var value = await _harness.Secrets.GenerateEdgeSecretAsync(CancellationToken.None);
        var present = await _harness.Secrets.GetStatusAsync(CancellationToken.None);
        using var directory = new TemporaryDirectory();
        var withoutFile = await new DpapiSecretService(
                new EphemeralDataProtectionProvider(),
                Options.Create(new SecretManagementSettings { SecretFilePath = Path.Combine(directory.Path, "none.dpapi") }),
                NullLogger<DpapiSecretService>.Instance)
            .GetStatusAsync(CancellationToken.None);

        missing.Secrets["GatewayEdgeSecret"].Should().Be(SecretStatus.NotConfigured);
        present.Secrets["GatewayEdgeSecret"].Should().Be(SecretStatus.Configured);
        withoutFile.Secrets["GatewayEdgeSecret"].Should().Be(SecretStatus.NotConfigured);
        (await _harness.Secrets.GetSecretAsync("GatewayEdgeSecret", CancellationToken.None))
            .Should().BeNull("the secret is not readable through the secret reader");
        value.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TheImpact_SignsNobodyOut_AndAsksForTheGatewayAlone()
    {
        var impact = SecretRotationImpact.Build(SecretOperation.GenerateEdgeSecret, new SecretRotationImpactSnapshot
        {
            UsersWithLiveAccessTokens = 11,
            UsersWithActiveSessions = 42,
            UsersWithActiveRefreshTokens = 37,
            UsersWithActiveIdpSessions = 9,
            PendingPasswordResets = 4,
            PendingTwoFactorChallenges = 2,
            ActiveWebhookKeys = 6
        }, ApprovalExpiry);

        impact.Operation.Should().Be(SecretOperation.GenerateEdgeSecret);
        impact.AffectedUsers.Should().Be(0, "no credential is computed under the edge secret");
        impact.Details.Should().BeEmpty();
        impact.RequiresApiRestart.Should().BeFalse("the API never reads it");
        impact.RequiresGatewayReconfiguration.Should().BeTrue("the gateway reads it at startup, and the proxy's rule carries it");
    }

    [Fact]
    public void TheGenerator_WritesThirtyTwoRandomBytes_InBase64Url()
    {
        var one = KeyMaterialGenerator.GenerateEdgeSecret();
        var two = KeyMaterialGenerator.GenerateEdgeSecret();

        one.Should().MatchRegex("^[A-Za-z0-9_-]{43}$");
        System.Buffers.Text.Base64Url.DecodeFromChars(one).Should().HaveCount(32);
        two.Should().NotBe(one);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory() => Directory.CreateDirectory(Path);

        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "edge-secret-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
                // A leaked temp directory must never fail a test run.
            }
        }
    }
}
