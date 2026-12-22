using Auth.Domain.Errors;
using ErrorOr;
using FluentValidation;
using MediatR;

namespace Auth.Application.Features.Users.CreateUsers;

/// <summary>
/// The manual entry: up to 20 people, each with the password the administrator hands over. Fewer than
/// the welcome message because each password is hashed with Argon2id, about a second for twenty, under
/// the one permit that <see cref="HashNewAccountPasswordsCommand"/> takes before anybody is saved.
/// </summary>
public sealed record CreateUsersCommand(
    IReadOnlyList<NewAccount> People,
    bool RequirePasswordChange) : IRequest<ErrorOr<BulkCreationResult>>
{
    /// <summary>The most people one request adds.</summary>
    public const int MostPeople = 20;

    /// <summary>The administrator adding them.</summary>
    public Guid CreatedBy { get; init; }

    /// <summary>The session their token belongs to: a role over the platform asks it for a recent proof.</summary>
    public Guid? ActorSessionId { get; init; }
}

/// <summary>Between one and <see cref="CreateUsersCommand.MostPeople"/> people; each is checked on its own.</summary>
public class CreateUsersCommandValidator : AbstractValidator<CreateUsersCommand>
{
    public CreateUsersCommandValidator()
    {
        RuleFor(x => x.People)
            .Must(people => people is { Count: >= 1 and <= CreateUsersCommand.MostPeople })
            .WithErrorCode(UserErrors.BulkCreationOutOfRange.Code);
    }
}
