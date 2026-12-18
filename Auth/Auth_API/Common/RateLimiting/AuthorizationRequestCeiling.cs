namespace Auth_API.Common.RateLimiting;

/// <summary>
/// R1's number (OI-326 PR E): the ceiling on the pending requests the OAuth authorization endpoint
/// stores, which live as long as <c>IdentityProvider:AuthorizationRequestLifetimeMinutes</c> says,
/// and on the codes it issues to one person's live session (<see cref="AuthorizationCodeBudget"/>).
/// </summary>
/// <remarks>
/// <para>
/// No number of its own: one window as long as a pending request lives, and the sign-in
/// allowance's permits for each of its windows in that lifetime. With the defaults, 20 a minute
/// for an hour: 1,200. A saved change to either number moves the ceiling with it.
/// </para>
/// <para>
/// Counted in the database since PR E (<see cref="AuthorizationRequestLimits"/>): a network holds at
/// most this many live pending requests, and its /48 fifty times that (Q5); a person holds at most
/// this many live requests their sign-in completed, past which a completed request stays on its
/// network; and a person's live session is issued at most this many codes in one window, in each
/// instance of the API. Before PR E the <c>authorize</c> policy counted every request, the resume
/// included, on its network in a fixed window of this length.
/// </para>
/// </remarks>
public static class AuthorizationRequestCeiling
{
    /// <summary>The ceiling for <paramref name="login"/>'s allowance and pending requests that live <paramref name="requestLifetime"/>.</summary>
    /// <param name="login">The <c>login</c> policy's permits and window.</param>
    /// <param name="requestLifetime">How long a pending authorization request lives.</param>
    public static FixedWindowBudget For(FixedWindowBudget login, TimeSpan requestLifetime)
    {
        // The login permits times the lifetime over the login window, rounded up, in integers: a
        // double makes some exact quotients one too many (30 per 9 s over 300 s would be 1,001).
        var seconds = (long)Math.Min(Math.Ceiling(requestLifetime.TotalSeconds), int.MaxValue);
        long window = Math.Max(1, login.WindowSeconds);
        var permits = ((long)login.PermitLimit * seconds + window - 1) / window;
        return new FixedWindowBudget((int)Math.Clamp(permits, 1, int.MaxValue), (int)seconds);
    }
}
