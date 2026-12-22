using Auth.Application.Features.Users.Common;
using Auth.Application.Validators;
using Auth.Domain.Entities;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.CreateUsers;

/// <summary>
/// Adds each person by the rules of the form for one person (<see cref="NewAccountFieldsValidator"/>,
/// <see cref="NewAccountPassword"/>, <see cref="NewAccountWriter"/>), inside this request's one Argon2id
/// permit: sending that form's own command would ask for a second permit while holding the first.
/// </summary>
public class CreateUsersCommandHandler : IRequestHandler<CreateUsersCommand, ErrorOr<BulkCreationResult>>
{
    private static readonly NewAccountFieldsValidator Rules = new();

    private readonly BulkAccountCreation _creation;
    private readonly NewAccountPassword _password;
    private readonly NewAccountWriter _writer;

    public CreateUsersCommandHandler(BulkAccountCreation creation, NewAccountPassword password, NewAccountWriter writer)
    {
        _creation = creation;
        _password = password;
        _writer = writer;
    }

    public async Task<ErrorOr<BulkCreationResult>> Handle(CreateUsersCommand request, CancellationToken cancellationToken)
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

        var holdable = _creation.EnsureNewAccountsMayHold(roles.Value);
        if (holdable.IsError)
        {
            return holdable.Errors;
        }

        // Before anybody is added: refused afterwards, the accounts would exist without their role.
        var proved = await _creation.EnsureProvedAsync(request.CreatedBy, request.ActorSessionId, roles.Value, cancellationToken);
        if (proved.IsError)
        {
            return proved.Errors;
        }

        return await _creation.RunAsync(
            request.People,
            person => AddAsync(person, request),
            request.CreatedBy,
            request.ActorSessionId,
            welcome: false,
            cancellationToken);
    }

    /// <summary>One person, start to end with no way to be cancelled: the last step saves the account.</summary>
    private async Task<ErrorOr<Guid>> AddAsync(NewAccount person, CreateUsersCommand request)
    {
        var invalid = Rules.Validate(person).Errors.FirstOrDefault();
        if (invalid is not null)
        {
            return ValidationFailures.ToError(invalid);
        }

        var free = await _writer.EnsureAddressFreeAsync(person.Email, CancellationToken.None);
        if (free.IsError)
        {
            return free.Errors;
        }

        var passwordHash = await _password.HashAsync(person.Password!, nameof(person.Password), CancellationToken.None);
        if (passwordHash.IsError)
        {
            return passwordHash.Errors;
        }

        var user = User.Create(
            email: person.Email,
            passwordHash: passwordHash.Value,
            firstName: person.FirstName!,
            lastName: person.LastName!,
            createdBy: request.CreatedBy,
            phoneNumber: person.PhoneNumber,
            preferredLanguage: person.PreferredLanguage ?? "en",
            timeZone: person.TimeZone ?? "UTC",
            mustChangePassword: request.RequirePasswordChange,
            accountType: person.AccountType);

        var written = await _writer.WriteAsync(user, CancellationToken.None);
        return written.IsError ? written.Errors : written.Value.Id;
    }
}
