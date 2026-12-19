using Auth.Domain.Interfaces.Repositories;
using ErrorOr;

namespace Auth.Application.Interfaces;

/// <summary>
/// What bounds the OAuth authorization endpoint and its resume (OI-326 PR E), in place of the rate-limit
/// policy that counted every request on the network. Request-scoped; the API implements it, from the
/// request's own trusted address and the browser request barrier's class.
/// </summary>
/// <remarks>
/// <para>
/// R1: a pending request counts on the network that stored it, and on its /48, while it lives; once a
/// sign-in completes it, on that person instead, while that person has room; otherwise on its network
/// still. One number for all three ceilings of live requests: the sign-in allowance's permits for each of
/// its windows in a request's lifetime, 1,200 with the defaults, and fifty times that for a /48. A resume
/// is not counted: it writes no new pending request (owner, row 473).
/// </para>
/// <para>
/// The code budget: every code issued to a live session, at authorize or at a resume, first takes one
/// from its person's window in the kind of arrival its request came by (the class the browser request
/// barrier counts it in), in memory in each instance of the API, at the login policy's numbers: 20 a minute
/// with the defaults (owner, row 487). Nobody signing in reaches it; a script with one account's session
/// does, and a page on another site spends its own class only.
/// </para>
/// </remarks>
public interface IAuthorizationRequestLimits
{
    /// <summary>
    /// Where a pending request this request stores counts, and how many each of its layers may hold; or, when
    /// this instance found one of those layers full less than one login window before <paramref name="nowUtc"/>
    /// and the wait its refusal named has not passed, the error to return without asking the database, answered
    /// as <see cref="RefusePending"/>'s is.
    /// </summary>
    ErrorOr<PendingRequestCeiling> PendingCeiling(DateTime nowUtc);

    /// <summary>How many live completed requests one person may hold: the same number.</summary>
    int CompletedCeiling();

    /// <summary>
    /// Takes one code from the window of <paramref name="userId"/> in this request's kind of arrival, before
    /// the code is issued: success when it had room; otherwise the error to return, which the API answers with
    /// its rate limiter's own refusal, a 429 with a wait until the login window ends.
    /// </summary>
    ErrorOr<Success> TakeCode(Guid userId);

    /// <summary>
    /// The error to return for a pending request the database refused for <paramref name="ceiling"/>'s full
    /// layer; the API answers it with its rate limiter's own refusal, a 429 with a wait until
    /// <see cref="PendingRequestRefusal.RetryAtUtc"/>, and remembers the layer full until then, for one login
    /// window at most.
    /// </summary>
    Error RefusePending(PendingRequestCeiling ceiling, PendingRequestRefusal refusal, DateTime nowUtc);
}
