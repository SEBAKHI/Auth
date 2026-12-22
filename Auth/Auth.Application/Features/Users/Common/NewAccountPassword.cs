using Auth.Application.Interfaces;
using Auth.Application.Validators;
using ErrorOr;

namespace Auth.Application.Features.Users.Common;

/// <summary>
/// The password an administrator hands over with a new account: the policy, the breach corpus, then the
/// Argon2id hash. Only the handlers of requests that take an Argon2id permit hold it.
/// </summary>
public class NewAccountPassword
{
    private readonly IPasswordHasher _passwordHasher;
    private readonly PasswordValidator _passwordValidator;
    private readonly IPasswordBreachEvaluator _breachEvaluator;

    public NewAccountPassword(
        IPasswordHasher passwordHasher,
        PasswordValidator passwordValidator,
        IPasswordBreachEvaluator breachEvaluator)
    {
        _passwordHasher = passwordHasher;
        _passwordValidator = passwordValidator;
        _breachEvaluator = breachEvaluator;
    }

    /// <summary>The hash, or why the password is refused.</summary>
    /// <param name="password">The password.</param>
    /// <param name="property">The request member it came in, for the refusal's pointer.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<ErrorOr<string>> HashAsync(string password, string property, CancellationToken cancellationToken)
    {
        var validation = _passwordValidator.Validate(password, property);
        if (validation.IsError)
        {
            return validation.Errors;
        }

        // No-op when disabled; may warn and allow, or refuse.
        var breach = await _breachEvaluator.EvaluateAsync(password, cancellationToken);
        if (breach.IsError)
        {
            return breach.Errors;
        }

        return _passwordHasher.HashPassword(password);
    }
}
