using Auth.Application.Features.Authentication.ClassifyTokenClient;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// Which application a token request counts as (OI-178): the grant decides the key purpose, the
/// authenticator verifies, and a spent jti is not counted as its application.
/// </summary>
public class ClassifyTokenClientQueryHandlerTests
{
    private static readonly Guid Application = Guid.NewGuid();
    private readonly Mock<IClientAuthenticator> _authenticator = new();
    private readonly Mock<IClientAssertionJtiStore> _jtis = new();
    private readonly Mock<IApplicationRepository> _applications = new();
    private readonly Mock<IApplicationDelegationGrantRepository> _pairs = new();

    private Task<ErrorOr<VerifiedTokenClient>> Classify(string? grantType, string? audience = null) =>
        new ClassifyTokenClientQueryHandler(_authenticator.Object, _jtis.Object, _applications.Object, _pairs.Object).Handle(
            new ClassifyTokenClientQuery(grantType, "type", "assertion", "shop", "203.0.113.7", audience), CancellationToken.None);

    private void Verifies(MachineKeyPurpose purpose) =>
        _authenticator.Setup(a => a.VerifyAsync(It.IsAny<ClientAssertionRequest>(), purpose, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AuthenticatedClient(Guid.NewGuid(), "kid", Application, "shop", "jti-1", DateTime.UtcNow.AddMinutes(1)));

    [Theory]
    [InlineData("authorization_code", MachineKeyPurpose.SignIn)]
    [InlineData("refresh_token", MachineKeyPurpose.SignIn)]
    [InlineData("client_credentials", MachineKeyPurpose.Machine)]
    [InlineData("urn:ietf:params:oauth:grant-type:token-exchange", MachineKeyPurpose.Delegation)]
    public async Task AVerifiedAssertion_CountsAsItsApplication_WithThePurposeItsGrantRequires(string grant, MachineKeyPurpose purpose)
    {
        Verifies(purpose);

        var classified = await Classify(grant);

        classified.Value.Should().Be(new VerifiedTokenClient(
            Application, "jti-1", classified.Value.ExpiresAtUtc, DelegationTargetId: null,
            IsDelegation: purpose == MachineKeyPurpose.Delegation));
        _authenticator.Verify(a => a.VerifyAsync(
            It.Is<ClientAssertionRequest>(r => r.AssertionType == "type" && r.Assertion == "assertion" && r.ClientId == "shop"),
            purpose, It.IsAny<CancellationToken>()), Times.Once);
        _jtis.Verify(j => j.TryConsumeAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Never, "classifying spends nothing");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("password")]
    [InlineData("REFRESH_TOKEN")]
    public async Task AGrantThatTakesNoAssertion_IsNoApplication(string? grant)
    {
        Verifies(MachineKeyPurpose.SignIn);

        (await Classify(grant)).FirstError.Should().Be(AuthErrors.InvalidClient);
        _authenticator.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AnAssertionThatDoesNotVerify_IsNoApplication()
    {
        _authenticator.Setup(a => a.VerifyAsync(It.IsAny<ClientAssertionRequest>(), It.IsAny<MachineKeyPurpose>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AuthErrors.InvalidClient);

        (await Classify("refresh_token")).FirstError.Should().Be(AuthErrors.InvalidClient);
    }

    [Fact]
    public async Task ASpentAssertion_IsNoApplication()
    {
        // Whoever captured one valid assertion could replay it for its lifetime: refused by the
        // grant every time, it must not be counted on the application's budget first.
        Verifies(MachineKeyPurpose.SignIn);
        _jtis.Setup(j => j.IsSpentAsync(Application, "jti-1", It.IsAny<CancellationToken>())).ReturnsAsync(true);

        (await Classify("refresh_token")).FirstError.Should().Be(AuthErrors.InvalidClient);
    }

    // ===== OI-293: a token exchange counts on the budget of its pair =====

    private const string TokenExchange = "urn:ietf:params:oauth:grant-type:token-exchange";

    private Auth.Domain.Entities.Application Target(string code, bool open)
    {
        var target = Helpers.TestHelpers.CreateApplication(code: code);
        _applications.Setup(r => r.GetByCodeAsync(code, It.IsAny<CancellationToken>())).ReturnsAsync(target);
        _pairs.Setup(r => r.ExistsAsync(target.Id, Application, It.IsAny<CancellationToken>())).ReturnsAsync(open);
        return target;
    }

    [Fact]
    public async Task ATokenExchange_WhoseAudienceIsOpenToTheActor_CountsOnThatPair()
    {
        Verifies(MachineKeyPurpose.Delegation);
        var target = Target("CRM", open: true);

        var classified = await Classify(TokenExchange, audience: "CRM");

        classified.Value.ApplicationId.Should().Be(Application);
        classified.Value.DelegationTargetId.Should().Be(target.Id);
        classified.Value.IsDelegation.Should().BeTrue();
    }

    [Fact]
    public async Task ATokenExchange_WhoseAudienceIsNotOpenToTheActor_CountsOnTheActorAlone()
    {
        Verifies(MachineKeyPurpose.Delegation);
        Target("CRM", open: false);

        var classified = await Classify(TokenExchange, audience: "CRM");

        classified.Value.ApplicationId.Should().Be(Application);
        classified.Value.DelegationTargetId.Should().BeNull("a pair nobody opened opens no budget");
        classified.Value.IsDelegation.Should().BeTrue("it still never counts on the application's own budget");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("UNKNOWN")]
    public async Task ATokenExchange_WithoutAKnownAudience_CountsOnTheActorAlone_AndReadsNoPair(string? audience)
    {
        Verifies(MachineKeyPurpose.Delegation);

        var classified = await Classify(TokenExchange, audience);

        classified.Value.DelegationTargetId.Should().BeNull();
        classified.Value.IsDelegation.Should().BeTrue();
        _pairs.VerifyNoOtherCalls();
    }

    public static TheoryData<string> AudiencesNoCodeCanBe => new() { new string('A', 101), "urn:authsystem:machine", "https://crm.example.com" };

    [Theory]
    [MemberData(nameof(AudiencesNoCodeCanBe))]
    public async Task ATokenExchange_WithAnAudienceNoCodeCanBe_ReadsNothing(string audience)
    {
        Verifies(MachineKeyPurpose.Delegation);

        (await Classify(TokenExchange, audience)).Value.DelegationTargetId.Should().BeNull();
        _applications.VerifyNoOtherCalls();
        _pairs.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ATokenExchange_NamingTheActorItself_CountsOnTheActorAlone()
    {
        Verifies(MachineKeyPurpose.Delegation);
        var self = Helpers.TestHelpers.CreateApplication(id: Application, code: "MCP");
        _applications.Setup(r => r.GetByCodeAsync("MCP", It.IsAny<CancellationToken>())).ReturnsAsync(self);
        _pairs.Setup(r => r.ExistsAsync(Application, Application, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        (await Classify(TokenExchange, audience: "MCP")).Value.DelegationTargetId.Should().BeNull();
    }

    [Theory]
    [InlineData("authorization_code", MachineKeyPurpose.SignIn)]
    [InlineData("refresh_token", MachineKeyPurpose.SignIn)]
    [InlineData("client_credentials", MachineKeyPurpose.Machine)]
    public async Task AnyOtherGrant_NeverReadsTheAudience(string grant, MachineKeyPurpose purpose)
    {
        Verifies(purpose);
        Target("CRM", open: true);

        var classified = await Classify(grant, audience: "CRM");

        classified.Value.DelegationTargetId.Should().BeNull();
        classified.Value.IsDelegation.Should().BeFalse("it counts on its application's own budget, as before");
        _pairs.Verify(r => r.ExistsAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
