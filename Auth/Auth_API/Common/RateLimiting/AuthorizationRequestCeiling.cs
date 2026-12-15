namespace Auth_API.Common.RateLimiting;

/// <summary>
/// The window of the <c>authorize</c> policy (OI-326 B2): a storage ceiling per network on the
/// OAuth authorization endpoint and its resume, each of which may write a pending request that
/// lives as long as <c>IdentityProvider:AuthorizationRequestLifetimeMinutes</c> says.
/// </summary>
/// <remarks>
/// <para>
/// No number of its own: one window as long as a pending request lives, and the sign-in
/// allowance's permits for each of its windows in that lifetime. With the defaults, 20 a minute
/// for an hour: 1,200 an hour per network, and its /48 at fifty times that (Q5). So one network
/// starts no more pending requests in a window than it could have made sign-in attempts in that
/// time. The window is fixed, so requests made near its end live on into the next one: at most
/// twice the ceiling are pending at once (2,400 with the defaults). A saved change to either
/// number moves the ceiling with it.
/// </para>
/// <para>
/// Counted on the network until R1 (PR E), which counts a completed request on the person who
/// completed it.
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
