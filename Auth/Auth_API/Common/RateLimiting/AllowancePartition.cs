using System.Threading.RateLimiting;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// The rate-limit partition of a request an allowance of its own decided on before the limiter ran
/// (OI-326): the sign-in failure allowance, the passkey lookup allowance. No window for a request
/// it admitted, which it counts itself, and the limiter's own refusal for one it refused, with the
/// allowance's wait and the /48 layer's mark when that layer refused, so every refusal is the one
/// answer the limiter gives.
/// </summary>
internal static class AllowancePartition
{
    /// <summary>
    /// The partition for <paramref name="allowance"/>'s decision. Keys carry the settings version,
    /// like every other policy's; "|", never ":", so no address can spell them.
    /// </summary>
    public static RateLimitPartition<string> For(
        string allowance, int settingsVersion, bool admitted, TimeSpan retryAfter, bool onWideLayer) =>
        admitted
            ? RateLimitPartition.GetNoLimiter($"v{settingsVersion}|{allowance}|admitted")
            : RateLimitPartition.Get(
                $"v{settingsVersion}|{allowance}|refused|{(onWideLayer ? "ip48" : "ip")}|{retryAfter.Ticks}",
                _ => new RefusingLimiter(retryAfter, onWideLayer));
}
