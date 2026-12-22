using Auth.Application.Features.Users.Common;
using Auth.Domain.Entities;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.CreatePasswordlessUser;

/// <summary>
/// Adds the account through the same writer as the form for one person, with no password.
/// </summary>
public class CreatePasswordlessUserCommandHandler : IRequestHandler<CreatePasswordlessUserCommand, ErrorOr<Guid>>
{
    private readonly NewAccountWriter _writer;

    public CreatePasswordlessUserCommandHandler(NewAccountWriter writer)
    {
        _writer = writer;
    }

    public async Task<ErrorOr<Guid>> Handle(CreatePasswordlessUserCommand request, CancellationToken cancellationToken)
    {
        var free = await _writer.EnsureAddressFreeAsync(request.Email, cancellationToken);
        if (free.IsError)
        {
            return free.Errors;
        }

        var user = User.Create(
            email: request.Email,
            passwordHash: null,
            firstName: request.FirstName?.Trim() ?? string.Empty,
            lastName: request.LastName?.Trim() ?? string.Empty,
            createdBy: request.CreatedBy,
            phoneNumber: request.PhoneNumber,
            preferredLanguage: request.PreferredLanguage ?? "en",
            timeZone: request.TimeZone ?? "UTC",
            accountType: request.AccountType);

        var written = await _writer.WriteAsync(user, cancellationToken);
        return written.IsError ? written.Errors : written.Value.Id;
    }
}
