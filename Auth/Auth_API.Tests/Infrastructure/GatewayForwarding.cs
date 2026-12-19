using System.Security.Cryptography;
using System.Text;
using API_Gateway.Forwarding;
using Auth.Application.Configuration;
using Auth.Shared.Http;
using Auth_API.Common;
using Microsoft.AspNetCore.Http;
using Auth.Infrastructure.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Transforms.Builder;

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
        this IServiceCollection services, ForwardedForTrust trust = ForwardedForTrust.GatewayProof)
    {
        // And the counter it feeds with each request that carries a proof (OI-332 PR 2), as Program.cs registers it.
        services.TryAddSingleton(_ => new GatewayProofCounter(TimeProvider.System));
        return services.AddSingleton<IClientAddressResolver>(sp => new ClientAddressResolver(
            Proof, trust, NullLogger<ClientAddressResolver>.Instance, TimeProvider.System,
            sp.GetRequiredService<GatewayProofCounter>()));
    }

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

    /// <summary>The proof under <see cref="TestKey"/> as the wire format defines it, computed without the production helper.</summary>
    public static string KnownAnswerProof(string forwardedFor) =>
        Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(TestKey), Encoding.UTF8.GetBytes("oi-332:xff:" + forwardedFor)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// The request the gateway would forward for <paramref name="arriving"/>: its own transforms
    /// (<see cref="GatewayRequestTransforms"/>), built by YARP's transform builder as the gateway builds them,
    /// over <see cref="Proof"/>.
    /// </summary>
    public static async Task<HttpRequestMessage> ForwardThroughTheGatewayAsync(HttpContext arriving, string? gatewayToken = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddReverseProxy().AddTransforms(builderContext => GatewayRequestTransforms.Add(builderContext, gatewayToken, Proof));
        await using var provider = services.BuildServiceProvider();
        var transformer = provider.GetRequiredService<ITransformBuilder>().Build(
            new RouteConfig { RouteId = "auth-route", ClusterId = "auth-cluster", Match = new RouteMatch { Path = "/{**catch-all}" } },
            cluster: null);

        var outgoing = new HttpRequestMessage(HttpMethod.Post, "https://api.example.com/api/v1/auth/login");
        await transformer.TransformRequestAsync(arriving, outgoing, "https://api.example.com", CancellationToken.None);
        return outgoing;
    }
}
