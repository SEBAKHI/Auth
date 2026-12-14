using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using ErrorOr;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// One request's sign-in attempt, as the sign-in allowance sees it (OI-326 B1): the place
/// <see cref="Middleware.SignInAllowanceMiddleware"/> reserved for it, the success its handler marks
/// and the account that success names, and the bot check's refusal decided after the rate limiter
/// ran, which <see cref="SignInAllowanceResultFilter"/> answers with the limiter's own refusal.
/// Request-scoped.
/// </summary>
/// <remarks>
/// <para>
/// A success that names an account takes one success from that account's window when it is marked;
/// when the window is full, the success still goes on and keeps its place, as one failure of its
/// network. Nothing here refuses on an account's window (<see cref="SignInAccountWindows"/>).
/// </para>
/// <para>
/// The bot check's refusal needs an error for the handler to return, because a handler's result is
/// an ErrorOr. It returns <see cref="UserErrors.AccountLockedUntil"/> without a time, the sign-in
/// door's existing generic answer for "not from here, not now" (the per-address ceiling), and the
/// filter replaces that response with the rate limiter's 429 before anything is written, so it
/// never reaches the client.
/// </para>
/// </remarks>
public sealed class SignInAttemptContext(SignInAccountWindows accounts) : ISignInAllowance, ISignInAllowanceBotCheck
{
    /// <summary>The rate-limit policy whose allowance this is: the refusal logs name it.</summary>
    public const string PolicyName = "login";

    private SignInAdmission? _admission;
    private bool _accountTaken;
    private bool _accountsWindowWasFull;

    /// <summary>Whether the handler marked a success.</summary>
    public bool Succeeded { get; private set; }

    /// <summary>The bot check's refusal, decided after the rate limiter ran; null when there is none.</summary>
    public SignInRefusal? Refusal { get; private set; }

    /// <summary>
    /// Whether the request's place goes back when it ends: its handler marked a success, the account
    /// that success named had room in its window, and nothing refused it after the limiter. A request
    /// refused as the limiter refuses keeps its place, as one the limiter refused never had one to
    /// give back.
    /// </summary>
    public bool GivesItsPlaceBack => Succeeded && !_accountsWindowWasFull && Refusal is null;

    /// <summary>The admission the allowance gave this request, before the rate limiter.</summary>
    public void Hold(SignInAdmission admission) => _admission = admission;

    /// <inheritdoc />
    public void SecretAccepted(Guid? provedAccount)
    {
        Succeeded = true;

        // One success per request, taken at its first mark that names the account, and only by a
        // request that holds a place: a signed-in person proving themself again gives nothing back,
        // so it takes nothing from the window either.
        if (provedAccount is { } account && !_accountTaken && _admission?.Reservation is not null)
        {
            _accountTaken = true;
            _accountsWindowWasFull = !accounts.TryTake(account);
        }
    }

    /// <inheritdoc />
    public bool RequiresPassedCheck => _admission?.RequiresPassedCheck == true;

    /// <inheritdoc />
    public Error Refuse()
    {
        var admission = _admission
            ?? throw new InvalidOperationException("Only an attempt the allowance admitted above it can be refused for its bot check.");
        Refusal = new SignInRefusal(PolicyName + (admission.OnWideLayer ? "/48" : ""), admission.RetryAfter);
        return UserErrors.AccountLockedUntil(null);
    }
}

/// <summary>A refusal to answer with the rate limiter's 429: the allowance it names, and the wait.</summary>
/// <param name="Limiter">What the rejection log names: the policy, and the layer that refused.</param>
/// <param name="RetryAfter">What the client is told to wait.</param>
public sealed record SignInRefusal(string Limiter, TimeSpan RetryAfter);
