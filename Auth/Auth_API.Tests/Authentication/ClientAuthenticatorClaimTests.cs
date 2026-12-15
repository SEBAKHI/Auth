using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth.Infrastructure.Authentication;
using Auth_API.Tests.Authentication.ClientCredentials;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// OI-326 B2, D4 (b): the key an assertion claims is read before verification exactly as the
/// verifier reads it, since the verifier reads it through <see cref="ClientAuthenticator.ClaimedKeyId"/>
/// itself; reading it looks nothing up.
/// </summary>
public sealed class ClientAuthenticatorClaimTests : IDisposable
{
    private readonly MachineCredentials _credentials = new();
    private readonly Mock<IApplicationMachineKeyRepository> _keys = new();
    private readonly Mock<IClientAssertionJtiStore> _jtis = new();
    private readonly ClientAuthenticator _authenticator;

    public ClientAuthenticatorClaimTests()
    {
        var credential = new MachineKeyCredential(
            new ApplicationMachineKey(
                Guid.NewGuid(), Guid.NewGuid(), _credentials.Kid, "server", MachineClients.SigningAlgorithm,
                _credentials.PublicKey.PublicKeyJwk, DateTime.UtcNow.AddDays(-1), Guid.NewGuid(), null, null, null, null),
            MachineCredentials.ClientId);
        _keys.Setup(r => r.GetActiveByKidAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string kid, CancellationToken _) => kid == _credentials.Kid ? credential : null);
        _jtis.Setup(s => s.TryConsumeAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _authenticator = new ClientAuthenticator(
            _keys.Object,
            _jtis.Object,
            new ClientAssertionVerifier(TimeProvider.System),
            TestHelpers.CreateOptions(new JwtSettings { Issuer = MachineCredentials.Issuer }),
            NullLogger<ClientAuthenticator>.Instance);
    }

    public void Dispose() => _credentials.Dispose();

    private static ClientAssertionRequest Request(string? assertion, string? assertionType = ClientAuthenticator.JwtBearerAssertionType) =>
        new(assertionType, assertion, MachineCredentials.ClientId, "203.0.113.7");

    [Fact]
    public async Task ClaimedKeyId_OfAJwtBearerAssertion_IsTheKeyTheVerifierLooksUp()
    {
        var request = Request(_credentials.Assertion());

        var claimed = _authenticator.ClaimedKeyId(request);

        claimed.Should().Be(_credentials.Kid);
        _keys.Verify(r => r.GetActiveByKidAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never,
            "the claim is read before any key is looked up");

        var verified = await _authenticator.VerifyAsync(request, MachineKeyPurpose.Machine, CancellationToken.None);
        verified.IsError.Should().BeFalse();
        verified.Value.Kid.Should().Be(claimed, "the verifier looked up the very key the claim named");
        _keys.Verify(r => r.GetActiveByKidAsync(claimed!, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("urn:ietf:params:oauth:client-assertion-type:saml2-bearer", "assertion of another type")]
    [InlineData(null, "no type")]
    public void ClaimedKeyId_OfAnotherAssertionType_IsNone(string? assertionType, string because)
    {
        _authenticator.ClaimedKeyId(Request(_credentials.Assertion(), assertionType)).Should().BeNull(because);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("x")]
    public void ClaimedKeyId_OfNoReadableAssertion_IsNone(string? assertion)
    {
        _authenticator.ClaimedKeyId(Request(assertion)).Should().BeNull("the verifier would read no key either");
    }
}
