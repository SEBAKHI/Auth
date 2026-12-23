namespace Auth.Application.Security;

/// <summary>
/// A request that sets a password, and so has it checked against the breach corpus (OI-329, F1): the five
/// password-setting commands, the breach evaluator's only callers.
/// <see cref="Behaviors.PasswordBreachCheckBehavior{TRequest,TResponse}"/> asks the range service about the password
/// before the request takes an Argon2id permit, so no permit is held while that outside service answers.
/// </summary>
/// <remarks>
/// A guard test keeps the list: every request whose handler reaches <see cref="Interfaces.IBreachedPasswordChecker"/>
/// carries this marker.
/// </remarks>
public interface ICandidatePasswordRequest
{
    /// <summary>
    /// The password the request sets, exactly as its handler passes it to the breach evaluator; null when the request
    /// sets none (a sign-up that asks for no password).
    /// </summary>
    string? CandidatePassword { get; }

    /// <summary>
    /// Every password the request sets: <see cref="CandidatePassword"/> alone, but for the manual entry's hashing
    /// request, which carries one per person.
    /// </summary>
    IEnumerable<string> CandidatePasswords => CandidatePassword is { } password ? [password] : [];
}
