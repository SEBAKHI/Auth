using Auth.Application.Common.Argon2id;
using Auth.Application.Features.Users.Common;
using Auth.Application.Security;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.CreateUsers;

/// <summary>
/// The Argon2id part of the manual entry, on its own, so its permit is held while passwords are hashed
/// and never while accounts are saved (OI-341). Sent by <see cref="CreateUsersCommandHandler"/> alone,
/// which holds no permit itself and has saved nobody yet: a busy server refuses the whole batch here.
/// </summary>
/// <param name="Passwords">The passwords, each asked about in the breach corpus before the permit.</param>
public sealed record HashNewAccountPasswordsCommand(IReadOnlyList<string> Passwords)
    : IRequest<ErrorOr<IReadOnlyList<ErrorOr<string>>>>, IArgon2idWork, ICandidatePasswordRequest
{
    string? ICandidatePasswordRequest.CandidatePassword => null;

    IEnumerable<string> ICandidatePasswordRequest.CandidatePasswords => Passwords;
}

/// <summary>Answers each password's hash, or why it is refused, in the order given.</summary>
public class HashNewAccountPasswordsCommandHandler
    : IRequestHandler<HashNewAccountPasswordsCommand, ErrorOr<IReadOnlyList<ErrorOr<string>>>>
{
    private readonly NewAccountPassword _password;

    public HashNewAccountPasswordsCommandHandler(NewAccountPassword password)
    {
        _password = password;
    }

    public async Task<ErrorOr<IReadOnlyList<ErrorOr<string>>>> Handle(
        HashNewAccountPasswordsCommand request, CancellationToken cancellationToken)
    {
        var hashes = new List<ErrorOr<string>>(request.Passwords.Count);
        foreach (var password in request.Passwords)
        {
            // Nobody is saved yet, so a caller who left gives the permit back now.
            cancellationToken.ThrowIfCancellationRequested();
            hashes.Add(await _password.HashAsync(password, nameof(NewAccount.Password), cancellationToken));
        }

        return hashes;
    }
}
