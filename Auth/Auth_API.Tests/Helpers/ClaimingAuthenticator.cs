using Auth.Application.Interfaces;
using Auth_API.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Auth_API.Tests.Helpers;

/// <summary>
/// The request services the token classification resolves on a request it classifies (OI-326 B2,
/// D4 (b)): an authenticator asked only for the key an assertion claims, which its strict mock
/// pins, and the one client-address resolver (OI-332).
/// </summary>
internal static class ClaimingAuthenticator
{
    /// <summary>Services whose authenticator reads <paramref name="keyId"/> from every assertion; no key when null.</summary>
    public static IServiceProvider Services(string? keyId = null)
    {
        var authenticator = new Mock<IClientAuthenticator>(MockBehavior.Strict);
        authenticator.Setup(a => a.ClaimedKeyId(It.IsAny<ClientAssertionRequest>())).Returns(keyId);
        return new ServiceCollection()
            .AddSingleton(authenticator.Object)
            .AddTestClientAddressResolver()
            .BuildServiceProvider();
    }
}
