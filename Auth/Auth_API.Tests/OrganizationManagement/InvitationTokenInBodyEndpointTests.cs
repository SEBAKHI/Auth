using System.Net;
using System.Text.Json;
using Auth.Application.Behaviors;
using Auth.Application.DTOs;
using Auth.Application.Features.Organizations.AcceptInvitation;
using Auth.Application.Features.Organizations.GetInvitationByToken;
using Auth.Application.Features.Organizations.RegisterWithInvitation;
using Auth.Domain.Errors;
using Auth_API.Tests.Authentication.FirstParty;
using Auth_API.Tests.ErrorContract;
using ErrorOr;
using FluentValidation;
using MediatR;

namespace Auth_API.Tests.OrganizationManagement;

/// <summary>
/// OI-330: the invitation's three endpoints take its token from the request body. The REAL controller,
/// the real validation and the error contract, over stand-in handlers that know one token; what the
/// handlers do with it is their own tests'.
/// </summary>
public sealed class InvitationTokenInBodyEndpointTests
{
    private const string Preview = "/api/v1/Invitations/preview";
    private const string Register = "/api/v1/Invitations/register";
    private const string Accept = "/api/v1/Invitations/accept";
    private const string Token = "an-invitation-token";

    private static readonly Guid Organization = Guid.NewGuid();
    private static readonly Guid Person = Guid.NewGuid();

    public static TheoryData<string> Routes => [Preview, Register, Accept];

    [Fact]
    public async Task Preview_AnswersTheInvitationTheBodysTokenNames()
    {
        await using var host = await StartAsync();

        using var response = await host.PostAsync(Preview, $$"""{"token":"{{Token}}"}""");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await JsonAsync(response)).GetProperty("organizationName").GetString().Should().Be("Example Org");
    }

    [Fact]
    public async Task Register_TakesTheTokenAndTheNewAccountsFields_FromOneBody()
    {
        await using var host = await StartAsync();

        using var response = await host.PostAsync(Register,
            $$"""{"token":"{{Token}}","password":"a password","firstName":"Mia","lastName":"Member","preferredLanguage":"tr","timeZone":"Etc/UTC"}""");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await JsonAsync(response)).GetProperty("organizationId").GetGuid().Should().Be(Organization);
        host.Sender.Verify(s => s.Send(
            new RegisterWithInvitationCommand(Token, "a password", "Mia", "Member", "tr", "Etc/UTC"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Accept_IsTheSignedInCallers_AndNobodyElses()
    {
        await using var host = await StartAsync();

        using var signedOut = await host.PostAsync(Accept, $$"""{"token":"{{Token}}"}""");
        using var signedIn = await host.PostAsync(Accept, $$"""{"token":"{{Token}}"}""", asUser: Person);

        signedOut.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        signedIn.StatusCode.Should().Be(HttpStatusCode.OK);
        (await JsonAsync(signedIn)).GetProperty("organizationId").GetGuid().Should().Be(Organization);
        host.Sender.Verify(s => s.Send(
            new AcceptInvitationCommand(Token) { AcceptedBy = Person }, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task ATokenThatNamesNoInvitation_IsTheSame404(string route)
    {
        await using var host = await StartAsync();

        using var response = await host.PostAsync(route, """{"token":"another-token"}""", asUser: Person);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await JsonAsync(response)).GetProperty("code").GetString().Should().Be(OrganizationErrors.InvitationNotFoundByToken.Code);
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task AnEmptyToken_ANullOne_AndAMissingOne_AreTheSame400(string route)
    {
        await using var host = await StartAsync();

        foreach (var body in new[] { """{"token":""}""", """{"token":null}""", "{}" })
        {
            using var response = await host.PostAsync(route, body, asUser: Person);

            response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "of {0}", body);
            (await JsonAsync(response)).GetProperty("code").GetString().Should().Be("Organization.InvitationTokenRequired");
        }

        PublishedErrorCodes.All["Organization.InvitationTokenRequired"].Pointer.Should().Be("#/token");
    }

    [Fact]
    public async Task AMissingToken_BesideAnotherWrongField_IsNamedByItsPointer()
    {
        await using var host = await StartAsync();

        using var response = await host.PostAsync(Register, $$"""{"firstName":"{{new string('a', 500)}}"}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await JsonAsync(response)).GetProperty("errors").EnumerateArray()
            .Select(error => (error.GetProperty("code").GetString(), error.GetProperty("pointer").GetString()))
            .Should().Contain(("Organization.InvitationTokenRequired", "#/token"));
    }

    [Theory]
    [InlineData("GET", "/api/v1/Invitations/an-invitation-token")]
    [InlineData("POST", "/api/v1/Invitations/an-invitation-token/register")]
    [InlineData("POST", "/api/v1/Invitations/an-invitation-token/accept")]
    public async Task ThePathsThatHeldTheToken_AreGone(string method, string path)
    {
        await using var host = await StartAsync();

        using var response = await host.Client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        host.Sender.Invocations.Should().BeEmpty();
    }

    private static async Task<FirstPartyHost> StartAsync()
    {
        var host = await FirstPartyHost.StartAsync([FirstPartyHost.AccountsApp], cookieEnabled: false);
        Answer<GetInvitationByTokenQuery, InvitationPreviewDto>(host, new GetInvitationByTokenQueryValidator(), query => query.Token,
            new InvitationPreviewDto { OrganizationName = "Example Org" });
        Answer<RegisterWithInvitationCommand, RegisterWithInvitationResponse>(host, new RegisterWithInvitationCommandValidator(), command => command.Token,
            new RegisterWithInvitationResponse(Guid.NewGuid(), "invited@example.com", "Example Org", "Member", "Created.", Organization, null, null, null));
        Answer<AcceptInvitationCommand, InvitationAcceptResultDto>(host, new AcceptInvitationCommandValidator(), command => command.Token,
            new InvitationAcceptResultDto { Success = true, OrganizationId = Organization, MessageCode = "Invitation.Joined" });
        return host;
    }

    /// <summary>The request's real validation, then a handler that knows <see cref="Token"/> alone.</summary>
    private static void Answer<TRequest, TResponse>(
        FirstPartyHost host, IValidator<TRequest> validator, Func<TRequest, string> token, TResponse answer)
        where TRequest : IRequest<ErrorOr<TResponse>> =>
        host.Sender.Setup(s => s.Send(It.IsAny<TRequest>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<TResponse>> request, CancellationToken cancellationToken) =>
                new ValidationBehavior<TRequest, ErrorOr<TResponse>>([validator]).Handle(
                    (TRequest)request,
                    _ => Task.FromResult(token((TRequest)request) == Token
                        ? (ErrorOr<TResponse>)answer
                        : OrganizationErrors.InvitationNotFoundByToken),
                    cancellationToken));

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }
}
