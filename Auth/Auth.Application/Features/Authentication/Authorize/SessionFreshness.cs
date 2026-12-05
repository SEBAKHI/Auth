namespace Auth.Application.Features.Authentication.Authorize;

/// <summary>
/// How recent the sign-in behind a single sign-on session must be, by the application's
/// re-authentication window and the request's <c>max_age</c>: the stricter of the two, and no
/// limit when neither is set. Stated once, for authorize and for the accounts steps inside it
/// (the consent page, OI-293 P5), so a step never accepts a session authorize would send back to
/// sign in.
/// </summary>
internal static class SessionFreshness
{
    /// <summary>Whether a session minted at <paramref name="sessionCreatedAtUtc"/> is older than allowed at <paramref name="nowUtc"/>.</summary>
    /// <param name="sessionCreatedAtUtc">When the session's sign-in happened.</param>
    /// <param name="nowUtc">Now, from the caller's clock.</param>
    /// <param name="windowMinutes">The application's re-authentication window, when set.</param>
    /// <param name="maxAgeSeconds">The request's <c>max_age</c>, when it carried a usable one.</param>
    public static bool IsTooOld(DateTime sessionCreatedAtUtc, DateTime nowUtc, int? windowMinutes, int? maxAgeSeconds)
    {
        int? thresholdSeconds = windowMinutes is int minutes ? minutes * 60 : null;

        if (maxAgeSeconds is int requestSeconds)
        {
            thresholdSeconds = thresholdSeconds is int existing
                ? Math.Min(existing, requestSeconds)
                : requestSeconds;
        }

        return thresholdSeconds is int limit && (nowUtc - sessionCreatedAtUtc).TotalSeconds > limit;
    }
}
