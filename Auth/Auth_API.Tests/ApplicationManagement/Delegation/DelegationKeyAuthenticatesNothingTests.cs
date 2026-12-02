using System.Text.RegularExpressions;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.ClassifyTokenClient;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Infrastructure.Authentication;
using Auth_API.Tests.Authentication.ClientCredentials;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.ApplicationManagement.Delegation;

/// <summary>
/// OI-293 Part 2, U2: a key of purpose <see cref="MachineKeyPurpose.Delegation"/> exists from this
/// change on, but no grant accepts it until the token-exchange grant (Part 3). The real
/// authenticator and verifier, a real ES256 assertion; only the two stores are mocks.
/// </summary>
public sealed class DelegationKeyAuthenticatesNothingTests : IDisposable
{
    private static readonly Guid ApplicationId = Guid.NewGuid();

    private readonly MachineCredentials _credentials = new();
    private readonly Mock<IApplicationMachineKeyRepository> _keys = new();
    private readonly Mock<IClientAssertionJtiStore> _jtis = new();
    private MachineKeyPurpose _storedPurpose = MachineKeyPurpose.Delegation;

    public DelegationKeyAuthenticatesNothingTests()
    {
        _keys.Setup(r => r.GetActiveByKidAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string kid, CancellationToken _) => kid == _credentials.Kid
                ? new MachineKeyCredential(
                    new ApplicationMachineKey(
                        Guid.NewGuid(), ApplicationId, _credentials.Kid, null, MachineClients.SigningAlgorithm,
                        _credentials.PublicKey.PublicKeyJwk, DateTime.UtcNow.AddDays(-1), Guid.NewGuid(),
                        null, null, null, null, _storedPurpose),
                    MachineCredentials.ClientId)
                : null);
        _jtis.Setup(s => s.TryConsumeAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
    }

    public void Dispose() => _credentials.Dispose();

    private ClientAuthenticator Authenticator() => new(
        _keys.Object,
        _jtis.Object,
        new ClientAssertionVerifier(TimeProvider.System),
        TestHelpers.CreateOptions(new JwtSettings { Issuer = MachineCredentials.Issuer }),
        NullLogger<ClientAuthenticator>.Instance);

    private ClientAssertionRequest Request() => new(
        ClientAuthenticator.JwtBearerAssertionType, _credentials.Assertion(), MachineCredentials.ClientId, "203.0.113.7");

    /// <summary>
    /// Every purpose a grant asks for today: <c>authorization_code</c>, <c>refresh_token</c> and the
    /// server sign-out ask for SignIn, <c>client_credentials</c> for Machine.
    /// </summary>
    public static TheoryData<MachineKeyPurpose> GrantPurposes => new() { MachineKeyPurpose.SignIn, MachineKeyPurpose.Machine };

    [Theory]
    [MemberData(nameof(GrantPurposes))]
    public async Task Verify_ADelegationKey_ForAnyGrantPurposeOfToday_IsInvalidClient(MachineKeyPurpose required)
    {
        var verified = await Authenticator().VerifyAsync(Request(), required, CancellationToken.None);

        verified.IsError.Should().BeTrue();
        verified.FirstError.Code.Should().Be(AuthErrors.InvalidClient.Code);
    }

    [Theory]
    [MemberData(nameof(GrantPurposes))]
    public async Task Authenticate_ADelegationKey_ForAnyGrantPurposeOfToday_SpendsNothing(MachineKeyPurpose required)
    {
        var authenticated = await Authenticator().AuthenticateAsync(Request(), required, CancellationToken.None);

        authenticated.FirstError.Code.Should().Be(AuthErrors.InvalidClient.Code);
        _jtis.Verify(s => s.TryConsumeAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        _keys.Verify(r => r.RecordUsageAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Verify_TheSameAssertion_WithTheKeyAsASignInKey_Verifies()
    {
        // The control: the refusals above are about the purpose, not a broken assertion.
        _storedPurpose = MachineKeyPurpose.SignIn;

        var verified = await Authenticator().VerifyAsync(Request(), MachineKeyPurpose.SignIn, CancellationToken.None);

        verified.IsError.Should().BeFalse(verified.IsError ? verified.FirstError.Code : null);
        verified.Value.ApplicationId.Should().Be(ApplicationId);
    }

    [Theory]
    [InlineData("authorization_code")]
    [InlineData("refresh_token")]
    [InlineData("client_credentials")]
    public async Task Classify_ADelegationKey_IsNoApplication_SoTheRequestCountsOnItsAddress(string grant)
    {
        // The limiter counts a request on its application only when the classifier verifies its
        // assertion for the grant's purpose; a delegation key must not open that budget until the
        // token-exchange grant maps its own purpose (Part 3).
        var classified = await new ClassifyTokenClientQueryHandler(Authenticator(), _jtis.Object).Handle(
            new ClassifyTokenClientQuery(grant, ClientAuthenticator.JwtBearerAssertionType, _credentials.Assertion(),
                MachineCredentials.ClientId, "203.0.113.7"),
            CancellationToken.None);

        classified.FirstError.Should().Be(AuthErrors.InvalidClient);
    }

    [Fact]
    public async Task Classify_TheSameAssertion_WithTheKeyAsASignInKey_CountsAsItsApplication()
    {
        _storedPurpose = MachineKeyPurpose.SignIn;

        var classified = await new ClassifyTokenClientQueryHandler(Authenticator(), _jtis.Object).Handle(
            new ClassifyTokenClientQuery("refresh_token", ClientAuthenticator.JwtBearerAssertionType, _credentials.Assertion(),
                MachineCredentials.ClientId, "203.0.113.7"),
            CancellationToken.None);

        classified.IsError.Should().BeFalse();
        classified.Value.ApplicationId.Should().Be(ApplicationId);
    }

    [Fact]
    public void NoProductionCode_NamesTheDelegationPurpose_OutsideTheKeyAndPairPlumbing()
    {
        // A grant, the classifier or the authenticator that started to accept the purpose would
        // have to name it in code. Comments do not count. Part 3 adds the token-exchange grant and
        // the classifier to this list, on purpose.
        var naming = ApiSourceScan.ProductionSources()
            .Where(entry => entry.Source
                .Split('\n')
                .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                .Any(line => Regex.IsMatch(line, @"MachineKeyPurpose\.Delegation\b")))
            .Select(entry => Path.GetFileName(entry.File))
            .ToList();

        naming.Should().BeEquivalentTo(
        [
            "CreateMachineKeyCommandHandler.cs",
            "ApplicationDelegationGrantRepository.cs",
        ]);
    }
}
