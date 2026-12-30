using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using ErrorOr;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// One request's sign-in attempt, as the sign-in allowance sees it (OI-326 B1): the place
/// <see cref="Middleware.SignInAllowanceMiddleware"/> reserved for it, the success its handler marks
/// and what that success proved, whether the bot check asked its provider about the request's token,
/// the bot check's refusal decided after the rate limiter ran, which
/// <see cref="SignInAllowanceResultFilter"/> answers with the limiter's own refusal, and whether the
/// server's capacity refused the request before anything of it was checked. Request-scoped.
/// </summary>
/// <remarks>
/// <para>
/// A success takes one success from the window of what it proved (<see cref="SignInSuccessWindows"/>)
/// when it is marked; when the window is full, the success still goes on and keeps its place, as one
/// failure of its network (deviation 470 (b)). Nothing here refuses on such a window.
/// </para>
/// <para>
/// Above the allowance, an attempt that does not give its place back as a success keeps it only
/// when the bot check asked its provider about its token (deviation 471 (b)); otherwise its place
/// goes back. Within the allowance every attempt that does not succeed keeps its place.
/// </para>
/// <para>
/// An attempt the server's Argon2id gate refused before its handler ran, or whose caller left while it
/// waited at the gate, gives its place back uncounted, within the allowance or above it (OI-329, Q4;
/// deviation 494 (a)): the allowance counts guesses, and nothing was guessed. Its handler never ran, so
/// it marked nothing, and nothing was taken from any window. The sign-in with a new password (OI-318) is
/// the one whose handler asks the gate itself, for the change alone: it has judged its ticket and marked
/// its success by then, and a refusal gives its place back all the same.
/// </para>
/// <para>
/// The same first mark answers the sign-in page's passkey lookups (OI-326 B2): when it proves an
/// account, one lookup of that account from the same network, in a window still open, gets its
/// place back (<see cref="PasskeyLookupAllowance"/>).
/// </para>
/// <para>
/// The bot check's refusal needs an error for the handler to return, because a handler's result is
/// an ErrorOr. It returns <see cref="UserErrors.AccountLockedUntil"/> without a time, the sign-in
/// door's existing generic answer for "not from here, not now" (the per-address ceiling), and the
/// filter replaces that response with the rate limiter's 429 before anything is written, so it
/// never reaches the client.
/// </para>
/// </remarks>
public sealed class SignInAttemptContext(SignInSuccessWindows successes, PasskeyLookupAllowance lookups) : ISignInAllowance, ISignInAllowanceBotCheck
{
    /// <summary>The rate-limit policy whose allowance this is: the refusal logs name it.</summary>
    public const string PolicyName = "login";

    private SignInAdmission? _admission;
    private bool _successTaken;
    private bool _successWindowWasFull;
    private bool _providerAsked;
    private bool _nothingChecked;

    /// <summary>Whether the handler marked a success.</summary>
    public bool Succeeded { get; private set; }

    /// <summary>The bot check's refusal, decided after the rate limiter ran; null when there is none.</summary>
    public SignInRefusal? Refusal { get; private set; }

    /// <summary>
    /// Whether the request's place goes back as a success: its handler marked one, what that success
    /// proved had room in its window, and nothing refused it after the limiter.
    /// </summary>
    public bool GivesItsPlaceBack => Succeeded && !_successWindowWasFull && Refusal is null;

    /// <summary>
    /// Whether the request's place stays, as one failure of its network, when the request ends: its
    /// secret was put to the test, it did not give its place back as a success and, above the allowance,
    /// the bot check asked its provider about its token. A request refused as the limiter refuses keeps
    /// its place on that condition, as one the limiter refused never had one to give back; one the
    /// server's capacity refused before its handler ran, or whose caller left while it waited for that
    /// capacity, never keeps it (OI-329).
    /// </summary>
    public bool KeepsItsPlace => !_nothingChecked && !GivesItsPlaceBack && (!RequiresPassedCheck || _providerAsked);

    /// <summary>The admission the allowance gave this request, before the rate limiter.</summary>
    public void Hold(SignInAdmission admission) => _admission = admission;

    /// <inheritdoc />
    public void SecretAccepted(SignInProof proved)
    {
        ArgumentNullException.ThrowIfNull(proved);
        Succeeded = true;

        // One success per request, taken at its first mark, and only by a request that holds a
        // place: a signed-in person proving themself again gives nothing back, so it takes nothing
        // from any window either. The same mark answers one passkey lookup of the account it
        // proved, from the same network (OI-326 B2).
        if (!_successTaken && _admission is { Reservation: not null } admission)
        {
            _successTaken = true;
            _successWindowWasFull = !successes.TryTake(proved);
            lookups.Answered(admission.ClientAddress, proved);
        }
    }

    /// <inheritdoc />
    public bool RequiresPassedCheck => _admission?.RequiresPassedCheck == true;

    /// <inheritdoc />
    public void ProviderAsked() => _providerAsked = true;

    /// <summary>
    /// The server's capacity refused this request before its handler ran, or its caller left while it
    /// waited for that capacity (OI-329, <see cref="CapacityRefusal"/>): nothing of it was checked, so
    /// its place goes back uncounted.
    /// </summary>
    public void NothingChecked() => _nothingChecked = true;

    /// <inheritdoc />
    public Error Refuse()
    {
        var admission = _admission
            ?? throw new InvalidOperationException("Only an attempt the allowance admitted above it can be refused for its bot check.");
        Refusal = new SignInRefusal(PolicyName + (admission.OnWideLayer ? "/48" : ""), admission.RetryAfter);
        return SignInRefusal.Placeholder;
    }
}

/// <summary>A refusal to answer with the rate limiter's 429: the allowance it names, and the wait.</summary>
/// <param name="Limiter">What the rejection log names: the policy, and the layer that refused.</param>
/// <param name="RetryAfter">What is left to wait.</param>
/// <param name="Person">The person whose own allowance ran out; null when it was a network's or the server's capacity.</param>
public sealed record SignInRefusal(string Limiter, TimeSpan RetryAfter, string? Person = null)
{
    /// <summary>
    /// What a request refused so returns in place of its handler's result: <see cref="UserErrors.AccountLockedUntil"/>
    /// without a time, the sign-in door's generic answer for "not from here, not now". It never reaches the client:
    /// <see cref="SignInAllowanceResultFilter"/> replaces the response before anything of it is written.
    /// </summary>
    public static Error Placeholder => UserErrors.AccountLockedUntil(null);
}
