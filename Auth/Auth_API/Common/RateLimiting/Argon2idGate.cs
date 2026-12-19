using System.Threading.RateLimiting;
using Auth.Application.Interfaces;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// This process's one gate on concurrent Argon2id work (OI-329, owner decision D5 (a)): as many requests
/// that run Argon2id at once as the machine has processors for them, four times as many waiting behind them,
/// oldest first, each for a second at most. A property of the machine, read once at start-up, not a
/// setting.
/// </summary>
/// <remarks>
/// <para>
/// The numbers, as measured: Argon2id at this server's parameters reaches its highest rate at one check
/// per processor, and more at once only lengthens each check and grows the memory they hold; a queue of
/// four times the permits drains in about half a second at that rate, so a request that waits does not
/// wait long, and the second is a backstop for a slower machine.
/// </para>
/// <para>
/// The gate counts threads, not requests (F2): one check runs on <c>Password:Argon2Parallelism</c> threads, so the
/// permits are the processors divided by that, one at least. With the shipped parallelism of one, a permit per
/// processor.
/// </para>
/// <para>
/// A <see cref="ConcurrencyLimiter"/>, not a semaphore: its queue is bounded, so in a flood a request past
/// the queue is refused at once instead of joining an unbounded line of waiters. A request's own
/// cancellation is thrown as it is, and only a wait that ended with its request still there is a
/// refusal.
/// </para>
/// <para>
/// One gate per process: on a machine that runs several API processes (an IIS web garden), each has its
/// own, and together they allow that many times the processor count.
/// </para>
/// </remarks>
public sealed class Argon2idGate : IArgon2idGate, IDisposable
{
    /// <summary>The event code the start-up line begins with, for whoever counts it.</summary>
    public const string EventCode = "boot.argon2id-gate";

    /// <summary>The longest a request waits for a permit.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(1);

    private readonly ConcurrencyLimiter _limiter;
    private readonly TimeProvider _time;

    /// <param name="processorCount">The machine's processors.</param>
    /// <param name="parallelism">The threads one check runs on (<c>Password:Argon2Parallelism</c>).</param>
    /// <param name="time">The clock the wait is measured on.</param>
    public Argon2idGate(int processorCount, int parallelism, TimeProvider time)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(processorCount, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(parallelism, 1);

        ProcessorCount = processorCount;
        Parallelism = parallelism;
        PermitLimit = Math.Max(1, processorCount / parallelism);
        QueueLimit = 4 * PermitLimit;
        _time = time;
        _limiter = new ConcurrencyLimiter(new ConcurrencyLimiterOptions
        {
            PermitLimit = PermitLimit,
            QueueLimit = QueueLimit,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        });
    }

    /// <summary>The gate for this machine, sized by its processor count as it reads now.</summary>
    /// <param name="parallelism">The threads one check runs on, as the hasher is configured.</param>
    /// <param name="time">The clock the wait is measured on.</param>
    public static Argon2idGate ForThisMachine(int parallelism, TimeProvider time) =>
        new(Environment.ProcessorCount, parallelism, time);

    /// <summary>The processors the gate was sized by.</summary>
    public int ProcessorCount { get; }

    /// <summary>The threads one check runs on.</summary>
    public int Parallelism { get; }

    /// <summary>The requests that run Argon2id at once.</summary>
    public int PermitLimit { get; }

    /// <summary>The threads Argon2id runs on at most: each permitted check on its own.</summary>
    public int ThreadsAtMost => PermitLimit * Parallelism;

    /// <summary>The requests that wait for a permit, oldest first; one past them is refused at once.</summary>
    public int QueueLimit { get; }

    /// <inheritdoc />
    public TimeSpan RetryAfter => MaxWait;

    /// <inheritdoc />
    public async ValueTask<IDisposable?> TryEnterAsync(CancellationToken cancellationToken)
    {
        using var wait = new CancellationTokenSource(MaxWait, _time);
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, wait.Token);

        RateLimitLease lease;
        try
        {
            lease = await _limiter.AcquireAsync(1, waiting.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The second ended with the request still there: refused, not cancelled.
            return null;
        }

        if (lease.IsAcquired)
        {
            return lease;
        }

        // The queue was full: refused at once, without waiting.
        lease.Dispose();
        return null;
    }

    /// <summary>
    /// Writes the start-up line: the three numbers, and the processors and threads they come from, so an
    /// operator sees in the API's log what this machine allows.
    /// </summary>
    public void WriteStartupLine(Serilog.ILogger logger) =>
        logger.Information(
            EventCode + ": {PermitLimit} Argon2id checks at once ({ProcessorCount} processors, Argon2id parallelism {Parallelism}, "
            + "{ThreadsAtMost} threads at most), {QueueLimit} waiting, {MaxWaitSeconds} s of waiting at most; the numbers are "
            + "this API process's own",
            PermitLimit,
            ProcessorCount,
            Parallelism,
            ThreadsAtMost,
            QueueLimit,
            MaxWait.TotalSeconds);

    /// <inheritdoc />
    public void Dispose() => _limiter.Dispose();
}
