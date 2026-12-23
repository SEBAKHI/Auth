using Auth.Application.Features.Users.CreatePasswordlessUser;
using Auth.Domain.Errors;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.CreateUsers;

/// <summary>
/// Adds each person with <see cref="CreatePasswordlessUserCommand"/> and asks for the welcome message.
/// </summary>
public class CreateUsersWithWelcomeCommandHandler : IRequestHandler<CreateUsersWithWelcomeCommand, ErrorOr<BulkCreationResult>>
{
    private readonly BulkAccountCreation _creation;
    private readonly ISender _sender;

    public CreateUsersWithWelcomeCommandHandler(BulkAccountCreation creation, ISender sender)
    {
        _creation = creation;
        _sender = sender;
    }

    public async Task<ErrorOr<BulkCreationResult>> Handle(
        CreateUsersWithWelcomeCommand request,
        CancellationToken cancellationToken)
    {
        var sending = _creation.EnsureEmailSending();
        if (sending.IsError)
        {
            return sending.Errors;
        }

        var roles = await _creation.ReadRolesAsync(request.People, cancellationToken);
        if (roles.IsError)
        {
            return roles.Errors;
        }

        // An account without a password opens with a code sent to its address, whatever it holds.
        if (roles.Value.Any(held => BulkAccountCreation.GivesPlatformAuthority(held.Role, held.Permissions)))
        {
            return UserErrors.WelcomeCannotGivePlatformAuthority;
        }

        var givable = await _creation.EnsureMayGiveAsync(request.CreatedBy, roles.Value, cancellationToken);
        if (givable.IsError)
        {
            return givable.Errors;
        }

        return await _creation.RunAsync(
            request.People,
            (person, _) => _sender.Send(
                new CreatePasswordlessUserCommand(
                    person.Email,
                    person.FirstName,
                    person.LastName,
                    person.PhoneNumber,
                    person.PreferredLanguage,
                    person.TimeZone,
                    person.AccountType) { CreatedBy = request.CreatedBy },
                CancellationToken.None),
            request.CreatedBy,
            request.ActorSessionId,
            welcome: true,
            cancellationToken);
    }
}
