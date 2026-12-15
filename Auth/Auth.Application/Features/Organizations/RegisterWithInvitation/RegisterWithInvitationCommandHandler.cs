using System.Globalization;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Organizations.AcceptInvitation;
using Auth.Application.Features.Users.Common;
using Auth.Application.Interfaces;
using Auth.Application.Validators;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Options;
using Auth.Domain.Enums;

namespace Auth.Application.Features.Organizations.RegisterWithInvitation;

/// <summary>
/// Handler for registering a new account through an organization invitation.
/// Creates the user with the invited email marked as confirmed (token possession
/// proves mailbox ownership, same precedent as external-provider sign-up) and
/// accepts the invitation in the same step. No verification OTP is sent.
/// </summary>
public class RegisterWithInvitationCommandHandler
    : IRequestHandler<RegisterWithInvitationCommand, ErrorOr<RegisterWithInvitationResponse>>
{
    private readonly IUserRepository _userRepository;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly IPasswordHasher _passwordHasher;
    private readonly PasswordValidator _passwordValidator;
    private readonly IPasswordBreachEvaluator _breachEvaluator;
    private readonly IdentifierReservationGuard _reservationGuard;
    private readonly IMediator _mediator;
    private readonly IDomainEventDispatcher _eventDispatcher;
    private readonly IPendingRegistrationConsumer _pendingRegistrationConsumer;
    private readonly ICredentialHasher _credentialHasher;
    private readonly RegistrationSettings _registrationSettings;
    private readonly EmailSettings _emailSettings;
    private readonly ISignInAllowance _signInAllowance;
    private readonly ILogger<RegisterWithInvitationCommandHandler> _logger;

    public RegisterWithInvitationCommandHandler(
        IUserRepository userRepository,
        IOrganizationRepository organizationRepository,
        IPasswordHasher passwordHasher,
        PasswordValidator passwordValidator,
        IPasswordBreachEvaluator breachEvaluator,
        IdentifierReservationGuard reservationGuard,
        IMediator mediator,
        IDomainEventDispatcher eventDispatcher,
        IPendingRegistrationConsumer pendingRegistrationConsumer,
        ICredentialHasher credentialHasher,
        IOptionsSnapshot<RegistrationSettings> registrationSettings,
        IOptionsSnapshot<EmailSettings> emailSettings,
        ISignInAllowance signInAllowance,
        ILogger<RegisterWithInvitationCommandHandler> logger)
    {
        _pendingRegistrationConsumer = pendingRegistrationConsumer;
        _credentialHasher = credentialHasher;
        _registrationSettings = registrationSettings.Value;
        _emailSettings = emailSettings.Value;
        _userRepository = userRepository;
        _organizationRepository = organizationRepository;
        _passwordHasher = passwordHasher;
        _passwordValidator = passwordValidator;
        _breachEvaluator = breachEvaluator;
        _reservationGuard = reservationGuard;
        _mediator = mediator;
        _eventDispatcher = eventDispatcher;
        _signInAllowance = signInAllowance;
        _logger = logger;
    }

    public async Task<ErrorOr<RegisterWithInvitationResponse>> Handle(
        RegisterWithInvitationCommand request,
        CancellationToken cancellationToken)
    {
        // The door, before the token is even looked up.
        //
        // This is the third path that brings an account into existence for
        // somebody who is not signed in, and it was the one the console did not
        // mention while reporting the other two closed. The old justification for
        // leaving it uncovered was that an invitation means somebody already
        // decided this person belongs — true only once "somebody" is not simply
        // any signed-in user, which is what the organization-creation switch and
        // the removal of the token from the invite response together establish.
        //
        // Ahead of the lookup deliberately: a closed server that answered
        // differently for a real token and a made-up one would be an oracle for
        // whether a token is valid.
        if (!_registrationSettings.AllowInvitationRegistration)
        {
            _logger.LogInformation("Invitation registration refused from a closed server");
            return UserErrors.InvitationRegistrationClosed;
        }

        // All pre-checks run before creating the user so a failure cannot
        // leave a half-onboarded account behind.
        var invitation = await _organizationRepository.GetInvitationByTokenHashAsync(
            _credentialHasher.Candidates(CredentialPurpose.Invitation, request.Token), cancellationToken);
        if (invitation == null)
        {
            return OrganizationErrors.InvitationNotFoundByToken;
        }

        if (invitation.Status == InvitationStatus.Accepted)
        {
            return OrganizationErrors.InvitationAlreadyAccepted;
        }

        if (invitation.Status == InvitationStatus.Declined)
        {
            return OrganizationErrors.InvitationAlreadyDeclined;
        }

        if (invitation.Status == InvitationStatus.Cancelled)
        {
            return OrganizationErrors.InvitationAlreadyCancelled;
        }

        if (invitation.IsExpired())
        {
            invitation.MarkExpired();
            await _organizationRepository.UpdateInvitationAsync(invitation, cancellationToken);
            return OrganizationErrors.InvitationExpired;
        }

        var organization = await _organizationRepository.GetByIdAsync(invitation.OrganizationId, cancellationToken);
        if (organization == null)
        {
            return OrganizationErrors.NotFound(invitation.OrganizationId);
        }

        if (!organization.IsActive)
        {
            return OrganizationErrors.Inactive(invitation.OrganizationId);
        }

        // An existing account must go through the sign-in + accept path instead
        if (await _userRepository.ExistsByEmailAsync(invitation.Email.Value, cancellationToken))
        {
            return UserErrors.DuplicateEmail(invitation.Email.Value);
        }

        // The never-recycle policy: a permanently deleted identifier can never
        // be registered again (same response as an ordinary duplicate).
        var reservation = await _reservationGuard.EnsureNotReservedAsync(invitation.Email.Value, cancellationToken);
        if (reservation.IsError)
        {
            return reservation.Errors;
        }

        // What the sign-up must give (OI-215): the same switches as the public
        // sign-up. A password sent where none is required is held to the policy
        // and kept.
        var missing = SignUpRequirements.From(_registrationSettings, _emailSettings)
            .Missing(request.Password, request.FirstName, request.LastName);
        if (missing.Count > 0)
        {
            return missing;
        }

        var password = SignUpRequirements.Sent(request.Password) ? request.Password! : null;
        if (password is not null)
        {
            var passwordValidation = _passwordValidator.Validate(password, nameof(request.Password));
            if (passwordValidation.IsError)
            {
                return passwordValidation.Errors;
            }

            var breachResult = await _breachEvaluator.EvaluateAsync(password, cancellationToken);
            if (breachResult.IsError)
            {
                return breachResult.Errors;
            }
        }

        // No password, no hash: the account signs in by emailed code, whose first
        // session records the code as its first factor (D-215-1). This step issues
        // no session either way, as before.
        var passwordHash = password is null ? null : _passwordHasher.HashPassword(password);

        var user = User.Create(
            email: invitation.Email.Value,
            passwordHash: passwordHash,
            firstName: request.FirstName ?? string.Empty,
            lastName: request.LastName ?? string.Empty,
            createdBy: Guid.Empty,
            // Site language becomes the durable preference (explicit choice, else
            // the request culture) — notifications follow this language.
            preferredLanguage: Languages.Normalize(request.PreferredLanguage)
                ?? Languages.Normalize(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName)
                ?? Languages.Default,
            timeZone: request.TimeZone ?? "UTC");

        // The invitation token was delivered to this mailbox; possession proves ownership.
        user.ConfirmEmail(user.Id);

        await _userRepository.CreateAsync(user, cancellationToken);

        // The account exists: the request gives its place in the sign-in allowance back,
        // whatever comes next (OI-326 B1, E4), naming it.
        _signInAllowance.SecretAccepted(SignInProof.Account(user.Id));

        // The invitation proved the address; a verify-first row pending for it
        // is moot now that a Users row exists.
        await _pendingRegistrationConsumer.ConsumeAsync(user.Email.Value, cancellationToken);

        // User.Create raises UserCreatedEvent, and nothing here ever dispatched it, so a


        // self-registered account appeared with no audit row at all — the one event class


        // where the actor is a stranger rather than a known administrator.


        await _eventDispatcher.DispatchEventsAsync(user, cancellationToken);
        var acceptResult = await _mediator.Send(
            new AcceptInvitationCommand(request.Token) { AcceptedBy = user.Id },
            cancellationToken);

        if (acceptResult.IsError)
        {
            // The confirmed account exists and can sign in and accept manually.
            _logger.LogWarning(
                "User {UserId} registered via invitation {InvitationId} but acceptance failed: {Error}",
                user.Id, invitation.Id, acceptResult.FirstError.Description);
            return acceptResult.Errors;
        }

        _logger.LogInformation(
            "User {UserId} registered via invitation and joined organization {OrganizationId}",
            user.Id, invitation.OrganizationId);

        // The acceptance's own result, so a new account is sent on exactly as an existing one
        // would be (OI-192). Still no session here: the page signs in with the password just
        // chosen, through the ordinary login call, or by emailed code when it set none.
        var accepted = acceptResult.Value;
        return new RegisterWithInvitationResponse(
            user.Id,
            user.Email.Value,
            accepted.OrganizationName,
            accepted.RoleName,
            "Account created and invitation accepted. Please sign in.",
            accepted.OrganizationId,
            accepted.ApplicationRoleOutcome,
            accepted.Application,
            accepted.LaunchUrl);
    }
}
