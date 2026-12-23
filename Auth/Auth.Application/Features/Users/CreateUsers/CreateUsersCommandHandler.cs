using Auth.Application.Features.Users.Common;
using Auth.Application.Validators;
using Auth.Domain.Entities;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.CreateUsers;

/// <summary>
/// Adds each person by the rules of the form for one person (<see cref="NewAccountFieldsValidator"/>,
/// <see cref="NewAccountPassword"/>, <see cref="NewAccountWriter"/>). Everybody is checked first, then the
/// passwords of those who passed are hashed together (<see cref="HashNewAccountPasswordsCommand"/>), and
/// only then is anybody saved: no Argon2id permit is held while accounts, roles and records are written.
/// </summary>
public class CreateUsersCommandHandler : IRequestHandler<CreateUsersCommand, ErrorOr<BulkCreationResult>>
{
    private static readonly NewAccountFieldsValidator Rules = new();

    private readonly BulkAccountCreation _creation;
    private readonly NewAccountWriter _writer;
    private readonly ISender _sender;

    public CreateUsersCommandHandler(BulkAccountCreation creation, NewAccountWriter writer, ISender sender)
    {
        _creation = creation;
        _writer = writer;
        _sender = sender;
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

        var givable = await _creation.EnsureMayGiveAsync(request.CreatedBy, roles.Value, cancellationToken);
        if (givable.IsError)
        {
            return givable.Errors;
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

        var passwordHashes = await CheckAndHashAsync(request.People, cancellationToken);
        if (passwordHashes.IsError)
        {
            return passwordHashes.Errors;
        }

        return await _creation.RunAsync(
            request.People,
            (person, index) => AddAsync(person, passwordHashes.Value[index], request),
            request.CreatedBy,
            request.ActorSessionId,
            welcome: false,
            cancellationToken);
    }

    /// <summary>
    /// For each person, in the request's order, the hash of their password or why they are refused. An
    /// error for the whole request when the server is too busy to hash: nobody is added then.
    /// </summary>
    private async Task<ErrorOr<IReadOnlyList<ErrorOr<string>>>> CheckAndHashAsync(
        IReadOnlyList<NewAccount> people, CancellationToken cancellationToken)
    {
        var outcomes = new ErrorOr<string>[people.Count];
        var passed = new List<int>();
        for (var index = 0; index < people.Count; index++)
        {
            var refusal = await RefusalAsync(people[index], cancellationToken);
            if (refusal is { } error)
            {
                outcomes[index] = error;
            }
            else
            {
                passed.Add(index);
            }
        }

        if (passed.Count == 0)
        {
            return outcomes;
        }

        var hashes = await _sender.Send(
            new HashNewAccountPasswordsCommand([.. passed.Select(index => people[index].Password!)]), cancellationToken);
        if (hashes.IsError)
        {
            return hashes.Errors;
        }

        foreach (var (index, hash) in passed.Zip(hashes.Value))
        {
            outcomes[index] = hash;
        }

        return outcomes;
    }

    /// <summary>Why this person is refused before their password is looked at; null when they are not.</summary>
    private async Task<Error?> RefusalAsync(NewAccount person, CancellationToken cancellationToken)
    {
        var invalid = Rules.Validate(person).Errors.FirstOrDefault();
        if (invalid is not null)
        {
            return ValidationFailures.ToError(invalid);
        }

        var free = await _writer.EnsureAddressFreeAsync(person.Email, cancellationToken);
        return free.IsError ? free.FirstError : null;
    }

    /// <summary>Saves one person, with no way to be cancelled.</summary>
    private async Task<ErrorOr<Guid>> AddAsync(NewAccount person, ErrorOr<string> passwordHash, CreateUsersCommand request)
    {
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
