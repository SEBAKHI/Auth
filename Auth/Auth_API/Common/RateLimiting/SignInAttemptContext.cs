using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using ErrorOr;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// One request's sign-in attempt, as the sign-in allowance sees it (OI-326 B1): the place
/// <see cref="Middleware.SignInAllowanceMiddleware"/> reserved for it, the success its handler marks, the
/// account it names, and a refusal decided after the rate limiter ran, which
/// <see cref="SignInAllowanceResultFilter"/> answers with the limiter's own refusal. Request-scoped.
/// </summary>
/// <remarks>
/// A refusal decided here needs an error for the handler to return, because a handler's result is
/// an ErrorOr. It returns <see cref="UserErrors.AccountLockedUntil"/> without a time, the sign-in
/// door's existing generic answer for "not from here, not now" (the per-address ceiling), and the
/// filter replaces that response with the rate limiter's 429 before anything is written, so it
/// never reaches the client.
/// </remarks>
public sealed class SignInAttemptContext(SignInAccountWindows accounts) : ISignInAllowance, ISignInAllowanceBotCheck
{
    /// <summary>The rate-limit policy whose allowance this is: the refusal logs name it.</summary>
    public const string PolicyName = "login";

    private SignInAdmission? _admission;
    private Guid? _account;
    private bool _spent;

    /// <summary>Whether the handler marked a success.</summary>
    public bool Succeeded { get; private set; }

    /// <summary>A refusal decided after the rate limiter ran; null when there is none.</summary>
    public SignInRefusal? Refusal { get; private set; }

    /// <summary>
    /// Whether the request's place goes back when it ends: its handler marked a success, and nothing
    /// refused it after the limiter. A request refused as the limiter refuses keeps its place, as one
    /// the limiter refused never had one to give back: otherwise a right secret that a full account
    /// window refuses before it is spent could be sent again and again without counting.
    /// </summary>
    public bool GivesItsPlaceBack => Succeeded && Refusal is null;

    /// <summary>The admission the allowance gave this request, before the rate limiter.</summary>
    public void Hold(SignInAdmission admission) => _admission = admission;

    /// <inheritdoc />
    public void SecretAccepted()
    {
        Succeeded = true;
        CountOnTheAccount();
    }

    /// <inheritdoc />
    public Error? AccountRefusal(Guid accountId)
    {
        _account = accountId;
        if (!accounts.HasRoom(accountId))
        {
            // The account's own window, not the network's: the log says which.
            Refusal = new SignInRefusal($"{PolicyName}/account", accounts.Window);
            return UserErrors.AccountLockedUntil(null);
        }

        CountOnTheAccount();
        return null;
    }

    /// <inheritdoc />
    public bool RequiresPassedCheck => _admission?.RequiresPassedCheck == true;

    /// <inheritdoc />
    public Error Refuse()
    {
        var admission = _admission;
        Refusal = new SignInRefusal(
            PolicyName + (admission?.OnWideLayer == true ? "/48" : ""),
            admission?.RetryAfter ?? accounts.Window);
        return UserErrors.AccountLockedUntil(null);
    }

    /// <summary>
    /// A success counts on its account once both are known, in either order, and only when it gives
    /// a place back: a request that holds none (a signed-in person proving themself again) is
    /// counted on its person's own window by the rate limiter.
    /// </summary>
    private void CountOnTheAccount()
    {
        if (Succeeded && !_spent && Refusal is null && _admission?.Reservation is not null && _account is { } account)
        {
            _spent = true;
            accounts.Spend(account);
        }
    }
}

/// <summary>A refusal to answer with the rate limiter's 429: the allowance it names, and the wait.</summary>
/// <param name="Limiter">What the rejection log names: the policy, and the layer or window that refused.</param>
/// <param name="RetryAfter">What the client is told to wait.</param>
public sealed record SignInRefusal(string Limiter, TimeSpan RetryAfter);
