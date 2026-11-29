namespace Auth.Infrastructure.Authentication.BackchannelLogout;

/// <summary>
/// The fixed limits of back-channel logout delivery (OI-155 PR B2; amendments A-D1, A-D2, A-D7).
/// Not settings: they bound what one receiver can cost this server, and a test shortens the times
/// only to run in milliseconds.
/// </summary>
public sealed record BackchannelLogoutOptions
{
    /// <summary>The production limits.</summary>
    public static BackchannelLogoutOptions Default { get; } = new();

    /// <summary>
    /// Notices queued and not yet read, across every application; a notice past it is dropped. The
    /// notices read and waiting in their application's lane are bounded by the same number, so at
    /// most twice it are held in memory.
    /// </summary>
    public int QueueCapacity { get; init; } = 10_000;

    /// <summary>
    /// Notices one application may have waiting in its lane; a notice past it is dropped. Half the
    /// capacity, so a mass end of one application's sessions behind a receiver that hangs leaves
    /// room for every other application's notices.
    /// </summary>
    public int MaxWaitingPerApplication { get; init; } = 5_000;

    /// <summary>Requests in flight across every application.</summary>
    public int MaxConcurrentSends { get; init; } = 8;

    /// <summary>
    /// Notices in progress per application, retries and waits included: a receiver that hangs
    /// holds at most this many of <see cref="MaxConcurrentSends"/>, never all of them.
    /// </summary>
    public int MaxConcurrentSendsPerApplication { get; init; } = 2;

    /// <summary>One attempt's whole time, from the connection to the response's headers.</summary>
    public TimeSpan AttemptTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The waits before the second and the third attempt after a network error, a timeout, a 5xx
    /// or a 429. Their count is the number of retries.
    /// </summary>
    public IReadOnlyList<TimeSpan> RetryDelays { get; init; } = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)];

    /// <summary>The wait before the one retry a 403 gets, with a new token (A-D2).</summary>
    public TimeSpan ForbiddenRetryDelay { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long an application's registration is reused before it is read again (A-D7).</summary>
    public TimeSpan RegistrationCacheLifetime { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How often the per-application summary line is written.</summary>
    public TimeSpan SummaryInterval { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Whether this machine may be reached: an <c>http</c> address on a loopback host is sent to
    /// (review F2), as the connect guard allows loopback. The Development environment only; the
    /// API sets it from the environment, as it does the guard's.
    /// </summary>
    public bool AllowLoopback { get; init; }
}
