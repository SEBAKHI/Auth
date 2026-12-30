using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Shared.Http;
using Auth.Shared.RateLimiting;
using ErrorOr;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// One request's limits at the OAuth authorization endpoint and its resume (OI-326 PR E): where a pending
/// request it stores counts (R1), the ceilings at R1's number, the code budget of the person a live session
/// names in the class the request came in, and a refusal of either, which <see cref="SignInAllowanceResultFilter"/>
/// answers with the rate limiter's own refusal. Request-scoped.
/// </summary>
/// <remarks>
/// <para>
/// A pending request counts where the <c>authorize</c> policy counted it before: on its network, in the
/// partition the browser request barrier counts it apart in when it does (OI-326 B3: a navigation from another
/// site, a framed silent sign-in), keyed as the policy keyed it without the settings version
/// (<c>[class:]ip:{network}</c>, and <c>[class:]ip48:{network}</c> for the /48). The numbers are the policy's:
/// <see cref="AuthorizationRequestCeiling"/>, and fifty times that for a /48 (Q5). A layer the database
/// found full is refused here for one login window at most, and never past the wait its refusal named
/// (<see cref="FullPendingPartitions"/>), so a flood from a full partition counts in the database at most once
/// per login window in each instance.
/// </para>
/// <para>
/// A refusal needs an error for the handler to return, because a handler's result is an ErrorOr. It returns
/// <see cref="UserErrors.AccountLockedUntil"/> without a time, as the sign-in allowance's refusal does
/// (<see cref="SignInAttemptContext"/>), and the filter replaces that response with the rate limiter's 429
/// before anything is written, so it never reaches the client: the same code, body and wait as a refusal of
/// the limiter, and no new code.
/// </para>
/// </remarks>
/// <param name="accessor">The request whose limits these are.</param>
/// <param name="codes">The code windows, one per person and class, at the login policy's numbers.</param>
/// <param name="ceiling">R1's number: the sign-in allowance's permits over a request's lifetime.</param>
/// <param name="full">The partitions this instance found full, each for one login window at most.</param>
public sealed class AuthorizationRequestLimits(
    IHttpContextAccessor accessor, AuthorizationCodeBudget codes, Func<FixedWindowBudget> ceiling, FullPendingPartitions full)
    : IAuthorizationRequestLimits
{
    /// <summary>What the rejection log names for a pending request R1 refused: the policy it replaces.</summary>
    public const string PendingLimiter = "authorize";

    /// <summary>What the rejection log names for a code the person's budget refused, with the class as R1's is.</summary>
    public const string CodeLimiter = "authorize-code";

    /// <summary>The refusal to answer with the rate limiter's 429; null when there is none.</summary>
    public SignInRefusal? Refusal { get; private set; }

    /// <inheritdoc />
    public ErrorOr<PendingRequestCeiling> PendingCeiling(DateTime nowUtc)
    {
        var context = Request();
        var partition = BrowserRequestBarrier.PartitionPrefix(string.Empty, context);
        var source = RateLimitSubject.Address(RateLimitAddress.Parse(context.ResolveClientAddress().Address));
        var permits = ceiling().PermitLimit;
        var pending = new PendingRequestCeiling(
            source.Key(partition), source.WideKey(partition), permits, RateLimitWideLayer.PermitsFor(permits));

        return full.Of(pending, nowUtc) is { } known ? Refused(known, nowUtc) : pending;
    }

    /// <inheritdoc />
    public int CompletedCeiling() => ceiling().PermitLimit;

    /// <inheritdoc />
    public ErrorOr<Success> TakeCode(Guid userId)
    {
        // In the class the barrier counts the request in, as R1's partitions are (owner, row 487).
        var context = Request();
        return codes.TryTake(BrowserRequestBarrier.PartitionPrefix(string.Empty, context), userId, out var retryAfter)
            ? Result.Success
            : Refuse(CodeLimiter + Apart(context), retryAfter, userId.ToString());
    }

    /// <inheritdoc />
    public Error RefusePending(PendingRequestCeiling ceiling, PendingRequestRefusal refusal, DateTime nowUtc)
    {
        full.Remember(ceiling, refusal, nowUtc);
        return Refused(refusal, nowUtc);
    }

    private Error Refused(PendingRequestRefusal refusal, DateTime nowUtc) =>
        Refuse(
            // Named as a refusal of the policy was: the class a request counted apart is in, and the layer.
            PendingLimiter + Apart(Request()) + (refusal.OnWideLayer ? "/48" : ""),
            refusal.RetryAtUtc > nowUtc ? refusal.RetryAtUtc - nowUtc : TimeSpan.Zero);

    // The class a refusal's name carries, as the limiter's own names carried it: empty for the request's own.
    private static string Apart(HttpContext context) =>
        BrowserRequestBarrier.CountedApart(context) is { } apart ? ":" + apart : "";

    private Error Refuse(string limiter, TimeSpan retryAfter, string? person = null)
    {
        Refusal = new SignInRefusal(limiter, retryAfter, person);
        return SignInRefusal.Placeholder;
    }

    private HttpContext Request() =>
        accessor.HttpContext
        ?? throw new InvalidOperationException("The authorization endpoint's limits are read inside the request they bound.");
}
