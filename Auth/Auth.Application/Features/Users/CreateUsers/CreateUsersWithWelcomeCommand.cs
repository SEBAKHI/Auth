using Auth.Domain.Errors;
using ErrorOr;
using FluentValidation;
using MediatR;

namespace Auth.Application.Features.Users.CreateUsers;

/// <summary>
/// The welcome message: up to 100 people, added without a password and sent a message that tells them
/// their account is ready and that they sign in with a code sent to the address. No role it gives may
/// reach the platform, since the mailbox alone would then hold that authority.
/// </summary>
public sealed record CreateUsersWithWelcomeCommand(
    IReadOnlyList<NewAccount> People) : IRequest<ErrorOr<BulkCreationResult>>
{
    /// <summary>The most people one request adds.</summary>
    public const int MostPeople = 100;

    /// <summary>The administrator adding them.</summary>
    public Guid CreatedBy { get; init; }

    /// <summary>The session their token belongs to: a role over the platform asks it for a recent proof.</summary>
    public Guid? ActorSessionId { get; init; }
}

/// <summary>Between one and <see cref="CreateUsersWithWelcomeCommand.MostPeople"/> people; each is checked on its own.</summary>
public class CreateUsersWithWelcomeCommandValidator : AbstractValidator<CreateUsersWithWelcomeCommand>
{
    public CreateUsersWithWelcomeCommandValidator()
    {
        RuleFor(x => x.People)
            .Must(people => people is { Count: >= 1 and <= CreateUsersWithWelcomeCommand.MostPeople })
            .WithErrorCode(UserErrors.BulkCreationOutOfRange.Code);
    }
}
