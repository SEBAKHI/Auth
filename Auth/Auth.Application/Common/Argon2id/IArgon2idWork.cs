namespace Auth.Application.Common.Argon2id;

/// <summary>
/// A request whose handler reaches the password hasher, so may run Argon2id (OI-329, owner decision D5
/// (a)). <see cref="Behaviors.Argon2idGateBehavior{TRequest,TResponse}"/> takes one of the server's
/// Argon2id permits for it before its handler runs, and holds it until the handler returns or throws.
/// </summary>
/// <remarks>
/// <para>
/// Which requests carry it is not a choice made here: a guard test walks every handler's constructor,
/// and what each dependency's implementations depend on, down to the hasher, and fails when a request
/// whose handler reaches it lacks the marker, or a marked one's handler does not reach it. A request
/// whose handler holds the hasher only through a dependency it uses for something else carries it too:
/// the guard reads constructors, not calls.
/// </para>
/// <para>
/// One permit per request, not per Argon2id run: a request's runs happen one after another, so it never
/// uses more than one core at a time, and the permit is taken before anything of the request is spent.
/// </para>
/// <para>
/// A marked request is built in a controller, with two exceptions, each sent from a handler that holds no
/// permit and has written nothing yet, and that passes its refusal on: the manual entry of several people
/// sends <see cref="Features.Users.CreateUsers.HashNewAccountPasswordsCommand"/> (OI-341), and the sign-in
/// with a new password sends
/// <see cref="Features.Authentication.SignInWithNewPassword.ReplaceOwedPasswordCommand"/> (OI-318).
/// </para>
/// </remarks>
public interface IArgon2idWork;
