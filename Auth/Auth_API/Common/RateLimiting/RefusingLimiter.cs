using System.Threading.RateLimiting;
using Auth.Shared.RateLimiting;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// Refuses every request (the built-in limiters accept no permit limit of zero): the partition of
/// a request an allowance decided to refuse before the rate limiter ran. It holds nothing, so it
/// never idles out and never needs replenishing.
/// </summary>
/// <remarks>
/// Its refusal carries what the rejection handler reads from a window's own refusal: the wait,
/// when the allowance knows it, and the /48 layer's mark when that layer refused
/// (<see cref="RateLimitWideLayer.RefusalMetadata"/>). Without a wait the handler's fallback applies.
/// </remarks>
internal sealed class RefusingLimiter(TimeSpan? retryAfter = null, bool byWideLayer = false) : RateLimiter
{
    public override TimeSpan? IdleDuration => null;

    public override RateLimiterStatistics? GetStatistics() => new() { CurrentAvailablePermits = 0 };

    protected override RateLimitLease AttemptAcquireCore(int permitCount) => new Refusal(retryAfter, byWideLayer);

    protected override ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken) =>
        ValueTask.FromResult<RateLimitLease>(new Refusal(retryAfter, byWideLayer));

    private sealed class Refusal(TimeSpan? retryAfter, bool byWideLayer) : RateLimitLease
    {
        public override bool IsAcquired => false;

        public override IEnumerable<string> MetadataNames
        {
            get
            {
                if (retryAfter is not null)
                {
                    yield return MetadataName.RetryAfter.Name;
                }

                if (byWideLayer)
                {
                    yield return RateLimitWideLayer.RefusalMetadata;
                }
            }
        }

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            if (retryAfter is { } wait && metadataName == MetadataName.RetryAfter.Name)
            {
                metadata = wait;
                return true;
            }

            if (byWideLayer && metadataName == RateLimitWideLayer.RefusalMetadata)
            {
                metadata = "/48";
                return true;
            }

            metadata = null;
            return false;
        }
    }
}
