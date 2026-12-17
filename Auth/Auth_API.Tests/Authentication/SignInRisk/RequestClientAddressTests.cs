using System.Net;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.SignInRisk;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth_API.Common;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Auth_API.Tests.Authentication.SignInRisk;

/// <summary>
/// T7 of OI-332 PR 1: the sign-in comparison (S25, AD2) learns where the address really came from. Only an
/// address the gateway proved is <see cref="ClientAddressProvenance.Gateway"/> and is compared with the
/// account's history; S25's stand-in that marked every address as the gateway's is gone. Deliberate break:
/// give a Legacy address the gateway's provenance (B9); red.
/// </summary>
public sealed class RequestClientAddressTests
{
    private const string Public = "203.0.113.7";
    private const string Socket = "198.51.100.9";

    private static ClientAddress Current(Action<HttpRequest> request, ForwardedForTrust trust = ForwardedForTrust.GatewayProof)
    {
        var resolver = new ServiceCollection().AddTestClientAddressResolver(trust).BuildServiceProvider()
            .GetRequiredService<IClientAddressResolver>();
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(Socket);
        request(context.Request);

        return new RequestClientAddress(new HttpContextAccessor { HttpContext = context }, resolver).Current;
    }

    [Fact]
    public void AProvenAddress_IsTheGateways_AndIsCompared()
    {
        var current = Current(request => request.ForwardedFor(Public));

        current.Should().Be(new ClientAddress(Public, ClientAddressProvenance.Gateway));
        ClientNetworkClassifier.ComparableAddress(current.Address, current.Provenance).Should().Be(IPAddress.Parse(Public));
    }

    [Fact]
    public void AnUnprovenAddress_IsTheSocket_AndIsNeverCompared()
    {
        var current = Current(request => request.Headers["X-Forwarded-For"] = Public);

        current.Should().Be(new ClientAddress(Socket, ClientAddressProvenance.Socket));
        ClientNetworkClassifier.ComparableAddress(current.Address, current.Provenance).Should().BeNull();
    }

    [Fact]
    public void UnderLegacy_AStatedAddress_IsUnverified_AndIsNeverCompared()
    {
        var current = Current(request => request.Headers["X-Forwarded-For"] = Public, ForwardedForTrust.Legacy);

        current.Should().Be(new ClientAddress(Public, ClientAddressProvenance.Unverified),
            "any caller can state it, so it is never the gateway's");
        ClientNetworkClassifier.ComparableAddress(current.Address, current.Provenance).Should().BeNull();
    }

    [Fact]
    public void OutsideARequest_ThereIsNoAddress()
    {
        var resolver = new ServiceCollection().AddTestClientAddressResolver().BuildServiceProvider()
            .GetRequiredService<IClientAddressResolver>();

        new RequestClientAddress(new HttpContextAccessor(), resolver).Current.Should().Be(ClientAddress.None);
    }
}
