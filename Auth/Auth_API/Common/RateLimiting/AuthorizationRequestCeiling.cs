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
        var seconds = (int)Math.Ceiling(requestLifetime.TotalSeconds);
        var windows = (double)seconds / Math.Max(1, login.WindowSeconds);
        var permits = Math.Min(int.MaxValue, Math.Ceiling(login.PermitLimit * windows));
        return new FixedWindowBudget(Math.Max(1, (int)permits), seconds);
    }
}
