using Auth.Application.Features.AccountDeletion.RecoverAccountExternal;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.AccountDeletion;

/// <summary>
/// S10 T2 for recovery: a pending-deletion account is restored by a provider token from
/// an anonymous caller, exactly as sign-in accepts one, so a replayed token must be
/// refused here too, before the token is examined.
/// </summary>
/// <remarks>
/// Deliberate break, verified red: the guard moved after <c>ValidateTokenAsync</c>.
/// </remarks>
public class RecoverAccountExternalNonceTests
{
    private readonly Mock<IExternalAuthProvider> _provider = new();
    private readonly Mock<IExternalAuthProviderFactory> _providers = new();
    private readonly Mock<IUserExternalLoginRepository> _links = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IAccountDeletionRequestRepository> _requests = new();
    private readonly CapturingLogger<ExternalNonceGuard> _guardLog = new();

    public RecoverAccountExternalNonceTests()
    {
        _providers.Setup(f => f.GetProvider("google")).Returns(_provider.Object);
    }

    private RecoverAccountExternalCommandHandler Handler() => new(
        _providers.Object,
        _links.Object,
        _users.Object,
        _requests.Object,
        // Never reached: the refusal comes first.
        recoverer: null!,
        TestHelpers.CreateExternalNonceGuard(logger: _guardLog),
        new SignInAllowanceSpy());

    [Theory]
    [InlineData("victims-nonce", null, "MissingCookie")]
    [InlineData("victims-nonce", "hash:attackers-nonce", "Mismatch")]
    [InlineData(null, "hash:attackers-nonce", "MissingNonce")]
    public async Task RecoverExternal_NonceRejected_NeverValidatesToken(string? nonce, string? cookie, string reason)
    {
        var command = new RecoverAccountExternalCommand(
            "google", "stolen-id-token", nonce, null, "203.0.113.7", "Agent/1.0", NonceCookie: cookie);

        var result = await Handler().Handle(command, CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("ExternalAuth.NonceRequired");
        _provider.Verify(
            p => p.ValidateTokenAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _links.VerifyNoOtherCalls();
        _users.VerifyNoOtherCalls();
        // The recovery refusal now leaves evidence too, with the caller's address and agent.
        var entry = _guardLog.Entries.Should().ContainSingle().Subject;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Message.Should().Contain($"reason {reason}").And.Contain("client 203.0.113.7").And.Contain("agent Agent/1.0");
    }
}
