using System.Net;
using Auth.Application.Behaviors;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Login;
using Auth.Application.Features.Authentication.SignInWithNewPassword;
using ErrorOr;
using MediatR;
using static Auth_API.Tests.Authentication.FirstParty.FirstPartyHost;

namespace Auth_API.Tests.Authentication.FirstParty;

/// <summary>
/// OI-318 as a browser receives it: a sign-in held for a new password brings a ticket and no cookie, and the
/// new password brings the session and its cookies.
/// </summary>
public sealed class NewPasswordSignInEndpointTests
{
    private const string Path = "/api/v1/auth/change-password/sign-in";

    private static readonly string Body =
        """{"ticket":"a-ticket","newPassword":"NewPass1!","confirmNewPassword":"NewPass1!"}""";

    private static Task<FirstPartyHost> StartAsync() => FirstPartyHost.StartAsync([ConsoleApp], cookieEnabled: true);

    [Fact]
    public async Task AHeldSignIn_BringsTheTicket_AndNoTokenNoUserNoCookie()
    {
        await using var host = await StartAsync();
        host.Sender.Setup(s => s.Send(It.IsAny<LoginCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<LoginResponse>)new LoginResponse { RequiresPasswordChange = true, PasswordChangeTicket = "a-ticket" });

        var response = await host.PostAsync("/api/v1/auth/login", """{"email":"a@example.com","password":"x"}""", origin: ConsoleApp);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        SetCookies(response).Should().BeEmpty();
        var body = await JsonAsync(response);
        body.GetProperty("requiresPasswordChange").GetBoolean().Should().BeTrue();
        body.GetProperty("passwordChangeTicket").GetString().Should().Be("a-ticket");
        Held(body, "token").Should().BeNull();
        Held(body, "user").Should().BeNull();
        Held(body, "twoFactorToken").Should().BeNull();
    }

    [Fact]
    public async Task TheNewPassword_BringsTheSession_AndItsCookies()
    {
        await using var host = await StartAsync();
        SignInWithNewPasswordCommand? sent = null;
        host.Sender.Setup(s => s.Send(It.IsAny<SignInWithNewPasswordCommand>(), It.IsAny<CancellationToken>()))
            .Callback((IRequest<ErrorOr<LoginResponse>> command, CancellationToken _) => sent = (SignInWithNewPasswordCommand)command)
            .ReturnsAsync((ErrorOr<LoginResponse>)SignIn());

        var response = await host.PostAsync(Path, Body, origin: ConsoleApp);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        sent.Should().BeEquivalentTo(new { Ticket = "a-ticket", NewPassword = "NewPass1!", ConfirmNewPassword = "NewPass1!" });
        SetCookies(response).Should().Contain(header => header.StartsWith("auth_idp=", StringComparison.Ordinal))
            .And.Contain(header => header.StartsWith(RefreshCookieOf(ConsoleApp) + "=", StringComparison.Ordinal));
        (await JsonAsync(response)).GetProperty("token").GetProperty("accessToken").GetString().Should().Be("access-token");
    }

    [Fact]
    public async Task APageOfAnotherOrigin_IsRefused_BeforeAnythingIsRead()
    {
        await using var host = await StartAsync();

        var response = await host.PostAsync(Path, Body, origin: Sibling);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        host.Sender.Invocations.Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{"ticket":"","newPassword":"NewPass1!","confirmNewPassword":"NewPass1!"}""")]
    [InlineData("""{"ticket":null,"newPassword":"NewPass1!","confirmNewPassword":"NewPass1!"}""")]
    [InlineData("""{"newPassword":"NewPass1!","confirmNewPassword":"NewPass1!"}""")]
    public async Task ATicketThatIsNotThere_IsOneThatHasEnded(string body)
    {
        await using var host = await StartAsync();
        host.Sender.Setup(s => s.Send(It.IsAny<SignInWithNewPasswordCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<LoginResponse>> command, CancellationToken cancellationToken) =>
                new ValidationBehavior<SignInWithNewPasswordCommand, ErrorOr<LoginResponse>>([new SignInWithNewPasswordCommandValidator()])
                    .Handle((SignInWithNewPasswordCommand)command, _ => Task.FromResult((ErrorOr<LoginResponse>)SignIn()), cancellationToken));

        var response = await host.PostAsync(Path, body, origin: ConsoleApp);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ProblemCodeAsync(response)).Should().Be("Auth.SessionExpired");
        SetCookies(response).Should().BeEmpty();
    }

    /// <summary>The member's value, or null when it is null or left out of the answer.</summary>
    private static string? Held(System.Text.Json.JsonElement body, string member) =>
        body.TryGetProperty(member, out var value) && value.ValueKind != System.Text.Json.JsonValueKind.Null ? value.ToString() : null;
}
