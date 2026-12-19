using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Secrets.Common;
using Auth.Application.Features.Secrets.GenerateForwardingKey;
using Auth.Application.Features.Secrets.GetSecretStatus;
using Auth.Application.Features.Secrets.RequestSecretOperationChallenge;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Events;
using Auth.Domain.ReadModels.Secrets;
using Auth.Infrastructure.Security;
using Auth_API.Authorization;
using Auth.Shared.Http;
using Auth_API.Modules.Administration.Contracts;
using Auth_API.Modules.Administration.Controllers;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Auth_API.Tests.SecretManagement;

/// <summary>
/// T2-8 of OI-332 PR 2: the console's rotation of the API Gateway's forwarding key. Behind the step-up
/// (challenge, then code), the secrets file gets a new key, the answer carries none, the existing
/// <c>secrets.operation.executed</c> records it, the table's constraint accepts the operation, the status
/// says whether the key is there without its value, and the impact signs nobody out and asks for the API's
/// restart, then the gateway's. Deliberate break: the constraint without the operation; red.
/// </summary>
public sealed class ForwardingKeyRotationTests : IDisposable
{
    private static readonly DateTime ApprovalExpiry = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    private readonly KeyringTestHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    private static GenerateForwardingKeyCommandHandler HandlerOver(KeyringTestHarness harness) => new(
        harness.Secrets,
        harness.Challenges.Service,
        harness.Publisher.Object,
        harness.StorageMode,
        NullLogger<GenerateForwardingKeyCommandHandler>.Instance);

    private GenerateForwardingKeyCommandHandler Handler() => HandlerOver(_harness);

    private async Task<string?> KeyInTheFileAsync() =>
        (await _harness.Secrets.LoadSecretsAsync(CancellationToken.None)).GatewayForwardingKey;

    [Fact]
    public async Task WithApproval_TheFileHoldsANewKey_TheAnswerHasNone_AndTheOperationIsAudited()
    {
        var before = await KeyInTheFileAsync();
        before.Should().NotBeNullOrWhiteSpace("the harness's file was generated with every key");
        var challengeId = Guid.NewGuid();
        _harness.Challenges.WithApproval(challengeId, SecretOperation.GenerateForwardingKey, _harness.Admin);
        // A live token: the audit must not take the caller's, which a client that has gone cancels.
        using var request = new CancellationTokenSource();

        var result = await Handler().Handle(
            new GenerateForwardingKeyCommand(challengeId, _harness.Admin), request.Token);

        result.IsError.Should().BeFalse(string.Join("; ", result.ErrorsOrEmptyList.Select(e => e.Code)));
        result.Value.Should().Be(Result.Success, "the command answers with no key");
        var after = await KeyInTheFileAsync();
        after.Should().NotBeNullOrWhiteSpace().And.NotBe(before);
        ForwardedForProof.FromKey(after).Should().NotBeNull("the new key starts both hosts");
        _harness.Publisher.Verify(
            p => p.Publish(
                It.Is<SecretOperationExecutedEvent>(e =>
                    e.ChallengeId == challengeId
                    && e.Operation == SecretOperation.GenerateForwardingKey
                    && e.ExecutedBy == _harness.Admin
                    && e.Action == null),
                CancellationToken.None),
            Times.Once,
            "secrets.operation.executed records it, even if the caller has gone once the file is written");
    }

    [Fact]
    public async Task WithoutApproval_TheKeyStays_AndNothingIsAudited()
    {
        var before = await KeyInTheFileAsync();

        var result = await Handler().Handle(
            new GenerateForwardingKeyCommand(Guid.NewGuid(), _harness.Admin), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("Secret.ChallengeNotApproved");
        (await KeyInTheFileAsync()).Should().Be(before);
        _harness.Publisher.Verify(
            p => p.Publish(It.IsAny<SecretOperationExecutedEvent>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AnApprovalForTheGatewayToken_CannotRotateTheForwardingKey()
    {
        var before = await KeyInTheFileAsync();
        var challengeId = Guid.NewGuid();
        _harness.Challenges.WithApproval(challengeId, SecretOperation.GenerateGatewayToken, _harness.Admin);

        var result = await Handler().Handle(
            new GenerateForwardingKeyCommand(challengeId, _harness.Admin), CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("Secret.ChallengeNotApproved");
        (await KeyInTheFileAsync()).Should().Be(before);
    }

    /// <summary>
    /// Review of #234: in PlainText both hosts read the key from their own settings, so a key written to the secrets
    /// file would change nothing while the audit said it was executed. Refused on the mode in force, before the
    /// approval is spent, and already when the confirmation is asked for. Deliberate break: the handler's refusal
    /// removed; red. Both read the mode in force, not the configured one (review of #234, R2-6): here a certificate
    /// is configured while the process runs in PlainText, as Development without one does. Deliberate break: the
    /// confirmation request read from the configured mode; red.
    /// </summary>
    [Fact]
    public async Task InPlainText_TheRotationIsRefused_AndTheFileIsLeftAsItWas()
    {
        using var plain = new KeyringTestHarness(plainText: true);
        var before = (await plain.Secrets.LoadSecretsAsync(CancellationToken.None)).GatewayForwardingKey;
        var challengeId = Guid.NewGuid();
        plain.Challenges.WithApproval(challengeId, SecretOperation.GenerateForwardingKey, plain.Admin);

        var result = await HandlerOver(plain).Handle(
            new GenerateForwardingKeyCommand(challengeId, plain.Admin), CancellationToken.None);
        var asked = await new RequestSecretOperationChallengeCommandHandler(
                plain.Challenges.Service,
                plain.Approvals,
                TestHelpers.CreateOptions(new SecretManagementSettings { StorageMode = "Certificate" }),
                new ResolvedSecretStorageMode("PlainText", IsPlainText: true),
                plain.Publisher.Object,
                NullLogger<RequestSecretOperationChallengeCommandHandler>.Instance)
            .Handle(
                new RequestSecretOperationChallengeCommand(SecretOperation.GenerateForwardingKey, null, plain.Admin, null),
                CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(SecretErrors.SetNotSupportedInPlainText.Code);
        (await plain.Secrets.LoadSecretsAsync(CancellationToken.None)).GatewayForwardingKey.Should().Be(before);
        plain.Publisher.Verify(
            p => p.Publish(It.IsAny<SecretOperationExecutedEvent>(), It.IsAny<CancellationToken>()), Times.Never);
        asked.IsError.Should().BeTrue();
        asked.FirstError.Code.Should().Be(SecretErrors.SetNotSupportedInPlainText.Code, "no code is mailed for an operation that cannot run");
    }

    /// <summary>
    /// Review of #234 (R2-10): the status names the storage mode in force, the one both refusals read, so the
    /// console offers the rotation disabled, with its reason, where the server would refuse it. Deliberate break:
    /// the handler leaves the field unset; red.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheStatus_SaysWhetherPlainTextIsInForce(bool plainText)
    {
        var status = await StatusHandler("a key", "a key", plainText: plainText)
            .Handle(new GetSecretStatusQuery(), CancellationToken.None);

        status.IsError.Should().BeFalse();
        status.Value.PlainTextInForce.Should().Be(plainText, "a secrets file can exist while PlainText is in force");
    }

    /// <summary>
    /// R2-17 (the condition on one key, decided 2026-12-19): which restart a rotated key still waits for, from this
    /// process's state, for the notice the Secret keys page keeps up. The API first, while the key in the secrets
    /// file is not the key it runs with; then the gateway, while one of its proofs did not verify in the last ten
    /// minutes. With no gateway request in that window there is nothing to see, and nothing is shown; under
    /// PlainText, nothing either. Deliberate breaks: the API's state never reported; the gateway's never; red.
    /// </summary>
    [Theory]
    [InlineData("the new key", "the old key", 0, 0, false, ForwardingKeyRestart.Api)]
    [InlineData("the new key", "the old key", 5, 0, false, ForwardingKeyRestart.Api)]
    [InlineData("the new key", "the new key", 1, 30, false, ForwardingKeyRestart.Gateway)]
    [InlineData("the new key", "the new key", 0, 30, false, ForwardingKeyRestart.None)]
    [InlineData("the new key", "the new key", 0, 0, false, ForwardingKeyRestart.None)]
    [InlineData("the new key", "the old key", 5, 0, true, ForwardingKeyRestart.None)]
    [InlineData(null, "the old key", 0, 0, false, ForwardingKeyRestart.None)]
    public async Task TheStatus_SaysWhichRestartTheForwardingKeyWaitsFor(
        string? inFile, string inForce, int failed, int verified, bool plainText, ForwardingKeyRestart restart)
    {
        var status = await StatusHandler(inFile, inForce, failed, verified, plainText)
            .Handle(new GetSecretStatusQuery(), CancellationToken.None);

        status.IsError.Should().BeFalse();
        status.Value.ForwardingKeyRestart.Should().Be(restart);
    }

    /// <summary>
    /// Where the gateway check is off (Layout A) no gateway sends proofs, so a proof there is a caller's: it never
    /// asks to restart a gateway that is not there, while the API's own restart still shows. Deliberate break: the
    /// gateway's state read with the check off; red.
    /// </summary>
    [Fact]
    public async Task WhereTheGatewayCheckIsOff_OnlyTheApisRestartIsShown()
    {
        var gatewayOnly = await StatusHandler("the new key", "the new key", failed: 5, gatewayCheck: false)
            .Handle(new GetSecretStatusQuery(), CancellationToken.None);
        var apiToo = await StatusHandler("the new key", "the old key", failed: 5, gatewayCheck: false)
            .Handle(new GetSecretStatusQuery(), CancellationToken.None);

        gatewayOnly.Value.ForwardingKeyRestart.Should().Be(ForwardingKeyRestart.None, "a caller sent that proof, not a gateway");
        apiToo.Value.ForwardingKeyRestart.Should().Be(ForwardingKeyRestart.Api);
    }

    [Fact]
    public void TheFingerprint_SaysWhetherTwoKeysAreOne_AndNothingOfEither()
    {
        var fingerprint = ForwardingKeyInForce.FingerprintOf(GatewayForwarding.TestKey);

        fingerprint.Should().Be(ForwardingKeyInForce.FingerprintOf(" " + GatewayForwarding.TestKey + " "));
        fingerprint.Should().NotBe(ForwardingKeyInForce.FingerprintOf("another key"));
        fingerprint.Should().NotContain(GatewayForwarding.TestKey).And.MatchRegex("^[0-9A-F]{64}$");
        ForwardingKeyInForce.FingerprintOf("  ").Should().BeNull();
    }

    [Fact]
    public void TheApi_KeepsTheFingerprintOfTheKeyItRunsWith_ReadAsTheResolverReadsIt()
    {
        var program = ProgramText.WithoutComments("Auth_API");

        program.Should().MatchRegex(
            @"builder\.Services\.AddSingleton\(new ForwardingKeyInForce\(\s*" +
            @"ForwardingKeyInForce\.FingerprintOf\(builder\.Configuration\[ForwardedForProof\.KeyConfigurationKey\]\)\)\);");
        program.IndexOf("new ForwardingKeyInForce(", StringComparison.Ordinal)
            .Should().BeGreaterThan(program.IndexOf("\"forwarding-key check\"", StringComparison.Ordinal),
                "the same configuration the resolver's key was read from, after its check");
    }

    // The status handler over a secrets file that holds inFile, an API that runs with inForce, and the proofs counted.
    private static GetSecretStatusQueryHandler StatusHandler(
        string? inFile, string inForce, int failed = 0, int verified = 0, bool plainText = false, bool gatewayCheck = true)
    {
        var secrets = new Mock<IDpapiSecretService>();
        secrets.Setup(s => s.GetStatusAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SecretStatusResult { SecretFileExists = true });
        secrets.Setup(s => s.LoadSecretsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SecretConfiguration { GatewayForwardingKey = inFile });
        var proofs = new GatewayProofCounter(TimeProvider.System);
        for (var i = 0; i < failed; i++)
        {
            proofs.CountProof(verified: false);
        }

        for (var i = 0; i < verified; i++)
        {
            proofs.CountProof(verified: true);
        }

        return new GetSecretStatusQueryHandler(
            secrets.Object,
            new ResolvedSecretStorageMode(plainText ? "PlainText" : "Certificate", plainText),
            new ForwardingKeyInForce(ForwardingKeyInForce.FingerprintOf(inForce)),
            proofs,
            TestHelpers.CreateOptions(new GatewaySettings { ValidationEnabled = gatewayCheck }),
            NullLogger<GetSecretStatusQueryHandler>.Instance);
    }

    [Fact]
    public void AChallenge_ForTheRotation_NeedsNoValue_AndTakesNoKeyringAction()
    {
        var validator = new RequestSecretOperationChallengeCommandValidator();

        validator.Validate(new RequestSecretOperationChallengeCommand(
                SecretOperation.GenerateForwardingKey, Value: null, _harness.Admin, IpAddress: null))
            .IsValid.Should().BeTrue();
        validator.Validate(new RequestSecretOperationChallengeCommand(
                SecretOperation.GenerateForwardingKey, Value: null, _harness.Admin, IpAddress: null,
                Action: KeyringAction.Promote))
            .IsValid.Should().BeFalse("a keyring action is confirmed by its own ring's operation only");
    }

    [Fact]
    public async Task TheEndpoint_AnswersNoContent_BehindSecretsManage()
    {
        var sender = new Mock<ISender>();
        var admin = Guid.NewGuid();
        var challengeId = Guid.NewGuid();
        sender
            .Setup(s => s.Send(It.IsAny<GenerateForwardingKeyCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<Success>)Result.Success);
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

        var answer = await controller.GenerateForwardingKey(
            new ConfirmedSecretOperationRequest { ChallengeId = challengeId }, CancellationToken.None);

        answer.Should().BeOfType<NoContentResult>("the key is never sent back");
        sender.Verify(
            s => s.Send(
                It.Is<GenerateForwardingKeyCommand>(c => c.ChallengeId == challengeId && c.RequestedBy == admin),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "the confirmation and the administrator it belongs to reach the rotation");
        var method = typeof(SecretsController).GetMethod(nameof(SecretsController.GenerateForwardingKey))!;
        method.GetCustomAttribute<RequirePermissionAttribute>()!.Permission.Should().Be(PermissionCodes.Secrets.Manage);
        method.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>()
            .Should().ContainSingle(attribute => attribute.HttpMethods.Contains("POST") && attribute.Template == "generate/forwarding-key");
        method.GetCustomAttributes<ProducesResponseTypeAttribute>().Select(attribute => attribute.StatusCode)
            .Should().Contain(StatusCodes.Status409Conflict, "the refusal in PlainText is declared, so the console's types carry it");
    }

    [Fact]
    public async Task TheStatus_SaysWhetherTheKeyIsThere_AndNeverItsValue()
    {
        var withFile = await _harness.Secrets.GetStatusAsync(CancellationToken.None);
        using var directory = new TemporaryDirectory();
        var withoutFile = await new DpapiSecretService(
                new EphemeralDataProtectionProvider(),
                Options.Create(new SecretManagementSettings { SecretFilePath = Path.Combine(directory.Path, "none.dpapi") }),
                NullLogger<DpapiSecretService>.Instance)
            .GetStatusAsync(CancellationToken.None);

        withFile.Secrets["GatewayForwardingKey"].Should().Be(SecretStatus.Configured);
        withoutFile.Secrets["GatewayForwardingKey"].Should().Be(SecretStatus.NotConfigured);
        (await _harness.Secrets.GetSecretAsync("GatewayForwardingKey", CancellationToken.None))
            .Should().BeNull("the key is not readable through the secret reader");
    }

    [Fact]
    public void TheImpact_SignsNobodyOut_AndAsksForTheApiThenTheGateway()
    {
        var impact = SecretRotationImpact.Build(SecretOperation.GenerateForwardingKey, BusySnapshot, ApprovalExpiry);

        impact.Operation.Should().Be(SecretOperation.GenerateForwardingKey);
        impact.AffectedUsers.Should().Be(0, "no credential is computed under the forwarding key");
        impact.Details.Should().BeEmpty();
        impact.RequiresApiRestart.Should().BeTrue("the API reads the key at startup");
        impact.RequiresGatewayReconfiguration.Should().BeTrue("the gateway reads it at startup too");
    }

    [Fact]
    public void EveryOperation_HasAnImpactOfItsOwn_AndTheGatewayTokensIsUnchanged()
    {
        foreach (var operation in Enum.GetValues<SecretOperation>())
        {
            var build = () => SecretRotationImpact.Build(operation, BusySnapshot, ApprovalExpiry);
            build.Should().NotThrow($"{operation} needs its own case, never another operation's");
        }

        foreach (var operation in new[] { SecretOperation.GenerateGatewayToken, SecretOperation.ImportGatewayToken })
        {
            var impact = SecretRotationImpact.Build(operation, BusySnapshot, ApprovalExpiry);
            impact.AffectedUsers.Should().Be(BusySnapshot.UsersWithActiveSessions);
            impact.RequiresGatewayReconfiguration.Should().BeTrue();
        }

        var unknown = () => SecretRotationImpact.Build((SecretOperation)200, BusySnapshot, ApprovalExpiry);
        unknown.Should().Throw<ArgumentOutOfRangeException>("an operation without a case never borrows the gateway token's");
    }

    [Fact]
    public void TheTablesConstraint_AcceptsExactlyTheEnumsOperations()
    {
        var table = File.ReadAllText(Path.Combine(
            ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Tables", "Security", "SecretOperationChallenges.sql"));
        var check = Regex.Match(
            table, @"CONSTRAINT \[CK_SecretOperationChallenges_Operation\] CHECK \(\[Operation\] IN \(([^)]*)\)\)");

        check.Success.Should().BeTrue("the constraint is written as one IN list");
        check.Groups[1].Value.Split(',').Select(value => byte.Parse(value.Trim(), CultureInfo.InvariantCulture)).Order()
            .Should().Equal(Enum.GetValues<SecretOperation>().Select(operation => (byte)operation).Order(),
                "a member the table refuses fails at the first challenge, with a 500");
    }

    private static readonly SecretRotationImpactSnapshot BusySnapshot = new()
    {
        UsersWithLiveAccessTokens = 11,
        UsersWithActiveSessions = 42,
        UsersWithActiveRefreshTokens = 37,
        UsersWithActiveIdpSessions = 9,
        PendingPasswordResets = 4,
        PendingTwoFactorChallenges = 2,
        ActiveWebhookKeys = 6
    };

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory() => Directory.CreateDirectory(Path);

        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "authsystem-forwarding-rotation", Guid.NewGuid().ToString("N"));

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
