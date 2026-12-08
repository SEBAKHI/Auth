using System.Text.Json;
using Auth.Application.Features.Users.CreateUser;
using Auth_API.Common;
using Auth_API.Modules.UserManagement.Contracts;
using Auth_API.Modules.UserManagement.Controllers;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Auth_API.Tests.UserManagement.Commands;

/// <summary>
/// What <c>POST api/v1/users</c> hands the command about the change at first sign-in. The
/// handler tests build the command directly and the command defaults the flag to false, so a
/// controller that stopped passing it would compile and leave every other test green; this reads
/// the body with the API's own JSON settings and captures the command the controller sends.
/// </summary>
public class CreateUserRequirePasswordChangeHandOffTests
{
    private sealed class Sent : Exception;

    private readonly Mock<ISender> _sender = new();

    private UsersController Controller()
    {
        // The command is all these tests read: the sender stops there.
        _sender.Setup(s => s.Send(It.IsAny<IRequest<It.IsAnyType>>(), It.IsAny<CancellationToken>())).Throws<Sent>();
        return new UsersController(_sender.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }

    private static CreateUserRequest Bind(string member)
    {
        // MVC starts from the web defaults, then applies the API's settings (Program.cs).
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        ApiJsonOptions.Apply(options);

        var body = "{\"email\":\"new@example.com\",\"password\":\"ValidPass1!\","
            + "\"firstName\":\"New\",\"lastName\":\"User\"" + member + "}";

        return JsonSerializer.Deserialize<CreateUserRequest>(body, options)!;
    }

    [Theory]
    [InlineData(",\"requirePasswordChange\":true", true)]
    [InlineData(",\"requirePasswordChange\":false", false)]
    [InlineData("", false)]
    public async Task CreateUser_HandsTheRequestedChangeToTheCommand(string member, bool expected)
    {
        var request = Bind(member);

        var act = () => Controller().CreateUser(request, CancellationToken.None);

        await act.Should().ThrowAsync<Sent>();
        var command = _sender.Invocations.Should().ContainSingle().Subject
            .Arguments[0].Should().BeOfType<CreateUserCommand>().Subject;
        command.RequirePasswordChange.Should().Be(expected);
    }
}
