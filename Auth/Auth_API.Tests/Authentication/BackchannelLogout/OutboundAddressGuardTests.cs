using System.Net;
using System.Net.Sockets;
using Auth.Infrastructure.Authentication.BackchannelLogout;
using Auth.Infrastructure.Security;

namespace Auth_API.Tests.Authentication.BackchannelLogout;

/// <summary>
/// OI-155 PR B2, TB2-5 (amendment A-D6): the connect-time guard of back-channel logout. Every
/// address a host resolves to is checked when the connection is made, so a name that pointed at a
/// public address when it was saved and at a metadata address now is refused there.
/// </summary>
/// <remarks>
/// Deliberate break: <c>ConnectCallback</c> removed from <see cref="BackchannelLogoutHttp"/>, the
/// handler test connects to the loopback listener it must refuse (red).
/// </remarks>
public class OutboundAddressGuardTests
{
    private static readonly OutboundAddressGuard Production = new(allowPrivateNetworks: true, allowLoopback: false);
    private static readonly OutboundAddressGuard Development = new(allowPrivateNetworks: true, allowLoopback: true);
    private static readonly OutboundAddressGuard NoPrivateNetworks = new(allowPrivateNetworks: false, allowLoopback: false);

    [Theory]
    [InlineData("169.254.169.254")] // cloud metadata
    [InlineData("169.254.0.1")]
    [InlineData("fe80::1")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("100.64.0.1")]      // carrier-grade NAT
    [InlineData("192.0.0.8")]       // IETF protocol assignments
    [InlineData("192.0.2.10")]      // documentation
    [InlineData("198.18.0.1")]      // benchmarking
    [InlineData("198.51.100.7")]
    [InlineData("203.0.113.9")]
    [InlineData("224.0.0.1")]       // multicast
    [InlineData("239.255.255.250")]
    [InlineData("240.0.0.1")]       // reserved
    [InlineData("255.255.255.255")] // broadcast
    [InlineData("ff02::1")]
    [InlineData("::ffff:169.254.169.254")] // the metadata address, IPv4-mapped
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("64:ff9b::a9fe:a9fe")]     // NAT64
    [InlineData("2002:a9fe:a9fe::1")]      // 6to4
    [InlineData("2001::1")]                // Teredo
    [InlineData("2001:db8::1")]
    [InlineData("fec0::1")]
    [InlineData("::127.0.0.1")]            // IPv4-compatible
    [InlineData("100::1")]                 // discard
    [InlineData("::ffff:0:a9fe:a9fe")]     // the metadata address, IPv4-translated (RFC 6890; review F3)
    public void IsRefused_Always(string address)
    {
        Production.IsAllowed(IPAddress.Parse(address)).Should().BeFalse();
        Development.IsAllowed(IPAddress.Parse(address)).Should().Be(
            address is "::ffff:127.0.0.1",
            "only loopback opens in development, whatever form it takes");
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.10.0.1")]
    [InlineData("::1")]
    public void Loopback_IsAllowedInDevelopmentOnly(string address)
    {
        Production.IsAllowed(IPAddress.Parse(address)).Should().BeFalse();
        Development.IsAllowed(IPAddress.Parse(address)).Should().BeTrue();
    }

    [Theory]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.5")]
    [InlineData("172.31.255.254")]
    [InlineData("192.168.1.20")]
    [InlineData("fd12:3456::1")]
    [InlineData("::ffff:10.1.2.3")]
    public void APrivateNetwork_IsAllowedForBackchannelLogout_AndRefusedInTheOtherMode(string address)
    {
        Production.IsAllowed(IPAddress.Parse(address)).Should().BeTrue("an application's backend often lives on one");
        NoPrivateNetworks.IsAllowed(IPAddress.Parse(address)).Should().BeFalse();
    }

    [Theory]
    [InlineData("93.184.216.34")]
    [InlineData("172.32.0.1")]   // just past 172.16.0.0/12
    [InlineData("100.128.0.1")]  // just past 100.64.0.0/10
    [InlineData("2606:4700::1111")]
    public void APublicAddress_IsAllowed(string address)
    {
        Production.IsAllowed(IPAddress.Parse(address)).Should().BeTrue();
        NoPrivateNetworks.IsAllowed(IPAddress.Parse(address)).Should().BeTrue();
    }

    [Fact]
    public async Task AHostWithOneRefusedAddress_IsRefused_BeforeAnyConnection()
    {
        // A name that resolves to a public address and to the metadata one: one refused address
        // refuses the host, so the order of the answer cannot be used to slip past.
        var guard = new OutboundAddressGuard(true, false,
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34"), IPAddress.Parse("169.254.169.254") }));
        using var client = new HttpClient(BackchannelLogoutHttp.CreatePrimaryHandler(guard));

        var refusal = await RefusalAsync(() => client.PostAsync("http://receiver.example.com/logout", new StringContent("x")));

        refusal.Address.Should().Be(IPAddress.Parse("169.254.169.254"));
    }

    [Fact]
    public async Task AHostThatResolvesToNothing_IsRefused()
    {
        var guard = new OutboundAddressGuard(true, false, (_, _) => Task.FromResult(Array.Empty<IPAddress>()));
        using var client = new HttpClient(BackchannelLogoutHttp.CreatePrimaryHandler(guard));

        var refusal = await RefusalAsync(() => client.PostAsync("http://receiver.example.com/logout", new StringContent("x")));

        refusal.Address.Should().BeNull();
    }

    [Fact]
    public async Task AnAllowedAddress_IsConnectedTo_TheAddressThatWasChecked()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var answered = AnswerOnceAsync(listener);
        // The name resolves to this machine; in development loopback is allowed.
        var guard = new OutboundAddressGuard(true, true, (_, _) => Task.FromResult(new[] { IPAddress.Loopback }));
        using var client = new HttpClient(BackchannelLogoutHttp.CreatePrimaryHandler(guard)) { Timeout = TimeSpan.FromSeconds(10) };

        using var response = await client.PostAsync($"http://receiver.example.com:{port}/logout", new StringContent("x"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await answered;
    }

    [Fact]
    public async Task TheNamedClientsHandler_RefusesLoopbackOutsideDevelopment_AtConnectTime()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var production = new HttpClient(BackchannelLogoutHttp.CreatePrimaryHandler(allowLoopback: false));
        // The listener is there, so only the guard can refuse the connection.
        var refusal = await RefusalAsync(
            () => production.PostAsync($"http://127.0.0.1:{port}/backchannel-logout", new StringContent("x")));

        refusal.Address.Should().Be(IPAddress.Loopback);
        listener.Pending().Should().BeFalse("no connection reached the listener");
    }

    [Fact]
    public void TheNamedClientsHandler_FollowsNoRedirect_KeepsNoCookie_AndUsesNoProxy()
    {
        using var handler = BackchannelLogoutHttp.CreatePrimaryHandler(allowLoopback: false);

        handler.AllowAutoRedirect.Should().BeFalse();
        handler.UseCookies.Should().BeFalse();
        handler.AutomaticDecompression.Should().Be(DecompressionMethods.None);
        handler.UseProxy.Should().BeFalse("through a proxy the guard would check the proxy, not the receiver");
        handler.MaxConnectionsPerServer.Should().Be(8,
            "applications behind one host share its connections, so the per-application cap of two governs (D-B2-9 (a))");
        handler.MaxConnectionsPerServer.Should().Be(BackchannelLogoutOptions.Default.MaxConcurrentSends);
        handler.ConnectTimeout.Should().Be(BackchannelLogoutOptions.Default.AttemptTimeout,
            "the handler's own default is infinite, past the attempt's deadline (review F3)");
        handler.ConnectCallback.Should().NotBeNull();
    }

    /// <summary>The guard's refusal inside the handler's exception, wherever the runtime nests it.</summary>
    private static async Task<OutboundAddressRefusedException> RefusalAsync(Func<Task<HttpResponseMessage>> send)
    {
        var thrown = (await send.Should().ThrowAsync<HttpRequestException>()).Which;
        for (Exception? inner = thrown; inner is not null; inner = inner.InnerException)
        {
            if (inner is OutboundAddressRefusedException refusal)
            {
                return refusal;
            }
        }

        throw new Xunit.Sdk.XunitException("The request failed without the guard's refusal: " + thrown);
    }

    /// <summary>Answers one HTTP request on <paramref name="listener"/> with an empty 200.</summary>
    private static async Task AnswerOnceAsync(TcpListener listener)
    {
        using var accepted = await listener.AcceptTcpClientAsync();
        await using var stream = accepted.GetStream();
        var buffer = new byte[8192];
        var read = 0;
        while (!System.Text.Encoding.ASCII.GetString(buffer, 0, read).Contains(EndOfHeaders) && read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read));
            if (n == 0)
            {
                break;
            }

            read += n;
        }

        var answer = System.Text.Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK" + Crlf + "Content-Length: 0" + Crlf + "Connection: close" + EndOfHeaders);
        await stream.WriteAsync(answer);
    }

    private const string Crlf = "\r\n";
    private const string EndOfHeaders = Crlf + Crlf;
}
