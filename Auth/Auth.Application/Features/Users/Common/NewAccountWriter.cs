using Auth.Application.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;

namespace Auth.Application.Features.Users.Common;

/// <summary>
/// Writes an account an administrator adds, one at a time or many at once: the checks every new
/// address meets, the row, and what follows it. One place, so the form for one person and the batch
/// never drift apart.
/// </summary>
public class NewAccountWriter
{
    private readonly IUserRepository _userRepository;
    private readonly IdentifierReservationGuard _reservationGuard;
    private readonly IPendingRegistrationConsumer _pendingRegistrationConsumer;
    private readonly IDomainEventDispatcher _eventDispatcher;
    private readonly ILogger<NewAccountWriter> _logger;

    public NewAccountWriter(
        IUserRepository userRepository,
        IdentifierReservationGuard reservationGuard,
        IPendingRegistrationConsumer pendingRegistrationConsumer,
        IDomainEventDispatcher eventDispatcher,
        ILogger<NewAccountWriter> logger)
    {
        _userRepository = userRepository;
        _reservationGuard = reservationGuard;
        _pendingRegistrationConsumer = pendingRegistrationConsumer;
        _eventDispatcher = eventDispatcher;
        _logger = logger;
    }

    /// <summary>
    /// <c>User.DuplicateEmail</c> when an account holds the address, or held it and was destroyed: the
    /// never-recycle policy answers the same as an ordinary duplicate.
    /// </summary>
    public async Task<ErrorOr<Success>> EnsureAddressFreeAsync(string email, CancellationToken cancellationToken)
    {
        if (await _userRepository.ExistsByEmailAsync(email, cancellationToken))
        {
            return UserErrors.DuplicateEmail(email);
        }

        var reservation = await _reservationGuard.EnsureNotReservedAsync(email, cancellationToken);
        return reservation.IsError ? reservation.Errors : Result.Success;
    }

    /// <summary>
    /// Saves the account, then records it. <c>User.DuplicateEmail</c> when another request saved the
    /// address first; nothing is written then.
    /// </summary>
    public async Task<ErrorOr<User>> WriteAsync(User user, CancellationToken cancellationToken)
    {
        if (!await _userRepository.TryCreateAsync(user, cancellationToken))
        {
            return UserErrors.DuplicateEmail(user.Email.Value);
        }

        // From here the account exists: nothing waits on the caller. An administrator's policy, not a
        // proof, but a Users row exists for the address, so a verify-first row pending for it is moot.
        await _pendingRegistrationConsumer.ConsumeAsync(user.Email.Value, CancellationToken.None);

        _logger.LogInformation(
            "User created: {UserId} ({Email}) by {CreatedBy}",
            user.Id, EmailMasking.Mask(user.Email), user.CreatedBy);

        await _eventDispatcher.DispatchEventsAsync(user, CancellationToken.None);
        return user;
    }
}
