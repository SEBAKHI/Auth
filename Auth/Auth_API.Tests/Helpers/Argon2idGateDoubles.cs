using Auth.Application.Behaviors;
using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using Auth_API.Common.RateLimiting;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace Auth_API.Tests.Helpers;

/// <summary>
/// A real Argon2id gate (OI-329) with its one permit held and its queue full, so every request that asks it is refused
/// at once, until <see cref="OpenAsync"/>: then its queue's waiters reach the end of their second, on a clock the test
/// owns, and the held permit comes back, so the next request runs.
/// </summary>
internal sealed class FullArgon2idGate : IAsyncDisposable
{
    private readonly SteppingTimerClock _clock;
    private readonly List<Task<IDisposable?>> _queued;
    private IDisposable? _held;

    private FullArgon2idGate(Argon2idGate gate, SteppingTimerClock clock, IDisposable held, List<Task<IDisposable?>> queued)
    {
        Gate = gate;
        _clock = clock;
        _held = held;
        _queued = queued;
    }

    public Argon2idGate Gate { get; }

    public static async Task<FullArgon2idGate> CreateAsync()
    {
        var clock = new SteppingTimerClock(new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero));
        var gate = new Argon2idGate(1, 1, clock);
        var held = await gate.TryEnterAsync(CancellationToken.None)
            ?? throw new InvalidOperationException("A fresh gate gives its first permit.");
        var queued = Enumerable.Range(0, gate.QueueLimit).Select(_ => gate.TryEnterAsync(CancellationToken.None).AsTask()).ToList();
        queued.Should().OnlyContain(waiter => !waiter.IsCompleted, "the queue holds its waiters while the permit is held");
        return new FullArgon2idGate(gate, clock, held, queued);
    }

    /// <summary>The queue's waiters reach the end of their second, refused; then the held permit comes back.</summary>
    public async Task OpenAsync()
    {
        if (_held is null)
        {
            return;
        }

        _clock.Advance(Argon2idGate.MaxWait);
        (await Task.WhenAll(_queued).WaitAsync(TimeSpan.FromSeconds(30)))
            .Should().OnlyContain(permit => permit == null, "a waiter whose second ended is refused");
        _held.Dispose();
        _held = null;
    }

    public async ValueTask DisposeAsync()
    {
        await OpenAsync();
        Gate.Dispose();
    }
}

/// <summary>The request's capacity refusal (OI-329), recorded and counted as the API's records it.</summary>
internal sealed class RecordingCapacityRefusal : ICapacityRefusal
{
    private int _refusals;
    private int _callersWhoLeft;

    public int Refusals => Volatile.Read(ref _refusals);

    public int CallersWhoLeft => Volatile.Read(ref _callersWhoLeft);

    public System.Collections.Concurrent.ConcurrentQueue<string> Limiters { get; } = new();

    public System.Collections.Concurrent.ConcurrentQueue<TimeSpan> Waits { get; } = new();

    public Error Refuse(string limiter, TimeSpan retryAfter)
    {
        Interlocked.Increment(ref _refusals);
        Limiters.Enqueue(limiter);
        Waits.Enqueue(retryAfter);
        return UserErrors.AccountLockedUntil(null);
    }

    public void CallerLeft() => Interlocked.Increment(ref _callersWhoLeft);
}

/// <summary>
/// A sender over a real container (OI-329): MediatR as Program.cs adds it, with the Argon2id gate's behavior, in front
/// of the handler a test built, so whether the gate stands before that handler is decided by its request's marker and
/// the container, as in the API.
/// </summary>
internal static class Argon2idGatePipeline
{
    public static ServiceProvider Over<TRequest, TResponse>(
        IArgon2idGate gate, ICapacityRefusal refusal, IRequestHandler<TRequest, TResponse> handler)
        where TRequest : IRequest<TResponse>
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(gate);
        services.AddSingleton(refusal);
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssemblyContaining<IArgon2idGate>();
            cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(Argon2idGateBehavior<,>));
        });

        // After the assembly's own registration, so the test's handler is the one resolved.
        services.AddSingleton(handler);
        return services.BuildServiceProvider();
    }
}
