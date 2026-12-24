using System.Net;
using System.Security.Claims;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.ChangePassword;
using Auth.Domain.Constants;
using Auth_API.Modules.Authentication.Contracts;
using Auth_API.Modules.Authentication.Controllers;
using Auth_API.Tests.Infrastructure;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// S14 T4: the endpoint hands the command where the request came from. The per-address limit counts
/// by the address, and the lock lets a familiar source through by the address or the device; the
/// handler tests build their commands directly, so without this a lost one would leave CI green.
/// </summary>
/// <remarks>Deliberate break, verified red: the controller drops the device.</remarks>
public class ChangePasswordHandOffTests
{
    private sealed class Sent : Exception;

    [Fact]
    public async Task ChangePassword_HandsOverTheAddressTheBrowserAndTheDevice()
    {
        var userId = Guid.NewGuid();
        var http = new DefaultHttpContext
        {
            RequestServices = GatewayForwarding.ResolverOnly(),
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", userId.ToString())], "Bearer")),
        };
        http.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        http.Request.Headers.UserAgent = "Agent/1.0";
        http.Request.Headers[DeviceHeaderNames.DeviceId] = "device-1";
        // The command is all this test reads: the sender stops there.
        var sender = new Mock<ISender>();
        sender.Setup(s => s.Send(It.IsAny<IRequest<It.IsAnyType>>(), It.IsAny<CancellationToken>())).Throws<Sent>();
        var settings = new Mock<IOptionsSnapshot<IdentityProviderSettings>>();
        settings.Setup(s => s.Value).Returns(new IdentityProviderSettings());
        var controller = new AuthController(sender.Object, settings.Object, NullLogger<AuthController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
        };

        var act = () => controller.ChangePassword(
            new ChangePasswordRequest { CurrentPassword = "OldPass1!", NewPassword = "NewPass1!", ConfirmNewPassword = "NewPass1!" },
            CancellationToken.None);

        await act.Should().ThrowAsync<Sent>();
        var command = sender.Invocations.Should().ContainSingle().Subject.Arguments[0]
            .Should().BeOfType<ChangePasswordCommand>().Subject;
        command.UserId.Should().Be(userId);
        command.IpAddress.Should().Be("203.0.113.7");
        command.UserAgent.Should().Be("Agent/1.0");
        command.DeviceId.Should().Be("device-1");
    }
}
