using Auth.Application.Configuration;
using Auth.Shared.Http;
using Auth_API.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// The API Gateway as the tests play it (OI-332): a test server holds <see cref="TestKey"/>, and a request
/// that stands for a client behind the gateway carries <c>X-Forwarded-For</c> with the gateway's proof of it.
/// A request that sends the header without the proof is a caller that reaches the API directly.
/// </summary>
internal static class GatewayForwarding
{
    /// <summary>
    /// The forwarding key every test server holds: a test value, never a deployment's. The base64 of the 32 bytes
    /// 0 to 31, the shape the generators write, so both hosts would start with it.
    /// </summary>
    public const string TestKey = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";

    /// <summary>The proof under <see cref="TestKey"/>.</summary>
    public static readonly ForwardedForProof Proof = ForwardedForProof.FromKey(TestKey)!;

    /// <summary>
    /// Registers the one client-address resolver, as Program.cs does, over <see cref="TestKey"/>.
    /// </summary>
    public static IServiceCollection AddTestClientAddressResolver(
        this IServiceCollection services, ForwardedForTrust trust = ForwardedForTrust.GatewayProof) =>
        services.AddSingleton<IClientAddressResolver>(new ClientAddressResolver(
            Proof, trust, NullLogger<ClientAddressResolver>.Instance, TimeProvider.System));

    /// <summary>A provider with nothing but the resolver, for a context a test builds by hand.</summary>
    public static IServiceProvider ResolverOnly() =>
        new ServiceCollection().AddTestClientAddressResolver().BuildServiceProvider();

    /// <summary>Forwards the request for <paramref name="address"/>, as the gateway does: the header and its proof.</summary>
    public static HttpRequestMessage ForwardedFor(this HttpRequestMessage request, string address)
    {
        request.Headers.TryAddWithoutValidation(ForwardedForProof.CoveredHeaderName, address);
        request.Headers.TryAddWithoutValidation(ForwardedForProof.HeaderName, Proof.Sign(address));
        return request;
    }

    /// <inheritdoc cref="ForwardedFor(HttpRequestMessage, string)"/>
    public static HttpRequest ForwardedFor(this HttpRequest request, string address)
    {
        request.Headers[ForwardedForProof.CoveredHeaderName] = address;
        request.Headers[ForwardedForProof.HeaderName] = Proof.Sign(address);
        return request;
    }
}
