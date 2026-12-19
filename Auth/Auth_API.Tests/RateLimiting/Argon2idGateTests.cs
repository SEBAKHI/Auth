using System.Text.RegularExpressions;
using Auth.Application.Behaviors;
using Auth.Application.Common.Argon2id;
using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-329 (owner decision D5 (a)) T1 and T2: the Argon2id gate's three numbers, its start-up line, and what it does
/// with more requests than it has permits, on a real <see cref="System.Threading.RateLimiting.ConcurrencyLimiter"/>
/// and work that blocks until the test releases it; the second of waiting runs on a clock the test moves, so nothing
/// here depends on how fast the machine is. And <see cref="Argon2idGateBehavior{TRequest,TResponse}"/>: a permit per
/// marked request before its handler, back when the handler returns or throws, built by the container for marked
/// requests only, and registered last.
/// </summary>
/// <remarks>
/// Deliberate breaks, verified red: the permits at twice the processors; a queue without a bound; the permit not given
/// back when the handler throws.
/// </remarks>
public sealed class Argon2idGateTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

    #region T1: the numbers and the start-up line

    [Fact]
    public void ForThisMachine_RunsOneCheckPerProcessor_QueuesFourTimesAsMany_ForASecondAtMost()
    {
        using var gate = Argon2idGate.ForThisMachine(1, TimeProvider.System);

        gate.ProcessorCount.Should().Be(Environment.ProcessorCount);
        gate.PermitLimit.Should().Be(Environment.ProcessorCount, "the owner's number: the machine's processors (D5 (a))");
        gate.QueueLimit.Should().Be(4 * Environment.ProcessorCount);
        Argon2idGate.MaxWait.Should().Be(TimeSpan.FromSeconds(1));
        gate.RetryAfter.Should().Be(TimeSpan.FromSeconds(1), "the queue drains in less than a second");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(16)]
    public void TheNumbers_FollowTheProcessorCount(int processors)
    {
        using var gate = new Argon2idGate(processors, 1, TimeProvider.System);

        gate.PermitLimit.Should().Be(processors);
        gate.QueueLimit.Should().Be(4 * processors);
    }

    /// <summary>
    /// F2: the gate counts threads. One check runs on the configured parallelism's threads, so the permits are the
    /// processors divided by it, one at least.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the permits at the processor count whatever the parallelism.</remarks>
    [Theory]
    [InlineData(16, 1, 16)]
    [InlineData(16, 4, 4)]
    [InlineData(16, 3, 5)]
    [InlineData(16, 32, 1)]
    public void ThePermits_AreTheProcessorsDividedByTheParallelism(int processors, int parallelism, int permits)
    {
        using var gate = new Argon2idGate(processors, parallelism, TimeProvider.System);

        gate.PermitLimit.Should().Be(permits);
        gate.QueueLimit.Should().Be(4 * permits);
        gate.ThreadsAtMost.Should().Be(permits * parallelism);
    }

    [Fact]
    public void TheStartupLine_NamesTheThreeNumbers_AndTheProcessorsTheyComeFrom()
    {
        var sink = new Collect();
        using var logger = new LoggerConfiguration().MinimumLevel.Information().WriteTo.Sink(sink).CreateLogger();
        using var gate = new Argon2idGate(12, 4, TimeProvider.System);

        gate.WriteStartupLine(logger);

        var line = sink.Events.Should().ContainSingle().Subject;
        line.Level.Should().Be(LogEventLevel.Information);
        line.RenderMessage().Should().StartWith(Argon2idGate.EventCode + ":");
        ScalarOf(line, "PermitLimit").Should().Be(3);
        ScalarOf(line, "ProcessorCount").Should().Be(12);
        ScalarOf(line, "Parallelism").Should().Be(4);
        ScalarOf(line, "ThreadsAtMost").Should().Be(12);
        ScalarOf(line, "QueueLimit").Should().Be(12);
        ScalarOf(line, "MaxWaitSeconds").Should().Be(1d);
    }

    #endregion

    #region T2: permits, queue, wait

    [Fact]
    public async Task BeyondItsPermits_RequestsWait_BeyondTheQueue_TheyAreRefusedAtOnce_AndTheWaitersAfterTheSecond()
    {
        // Three processors: three run, twelve wait, the five past them are refused at once.
        const int Processors = 3, Waiting = 4 * Processors;
        var clock = new SteppingTimerClock(Start);
        using var gate = new Argon2idGate(Processors, 1, clock);
        var refusal = new RecordingCapacityRefusal();
        var work = new BlockingWork();
        var behavior = new Argon2idGateBehavior<GatedProbe, ErrorOr<Success>>(gate, refusal);

        var requests = Enumerable.Range(0, Processors + Waiting + 5)
            .Select(_ => behavior.Handle(new GatedProbe(), _ => work.RunAsync(), CancellationToken.None))
            .ToList();

        work.Running.Should().Be(Processors, "as many requests run at once as the machine has processors");
        requests.Count(request => request.IsCompleted).Should().Be(5, "the five past the queue are refused at once");
        refusal.Refusals.Should().Be(5);
        (await Task.WhenAll(requests.Where(request => request.IsCompleted)))
            .Should().AllSatisfy(result => result.FirstError.Code.Should().Be(UserErrors.AccountLockedUntil(null).Code));

        clock.Advance(Argon2idGate.MaxWait - TimeSpan.FromMilliseconds(1));
        requests.Count(request => !request.IsCompleted).Should().Be(Processors + Waiting, "the waiters wait the whole second");

        clock.Advance(TimeSpan.FromMilliseconds(1));
        var waiters = requests.Skip(Processors).Take(Waiting).ToList();
        (await Task.WhenAll(waiters).WaitAsync(TimeSpan.FromSeconds(30)))
            .Should().AllSatisfy(result => result.IsError.Should().BeTrue());
        refusal.Refusals.Should().Be(5 + Waiting, "with nothing given back, each waiter is refused when its second ends");
        work.Started.Should().Be(Processors, "no refused request reached its handler");
        refusal.Limiters.Should().AllBe(Argon2idGateBehavior<GatedProbe, ErrorOr<Success>>.Limiter);
        refusal.Waits.Should().AllSatisfy(wait => wait.Should().Be(TimeSpan.FromSeconds(1)));

        work.Release();
        (await Task.WhenAll(requests.Take(Processors)).WaitAsync(TimeSpan.FromSeconds(30)))
            .Should().AllSatisfy(result => result.IsError.Should().BeFalse());
    }

    [Fact]
    public async Task AWaiter_RunsAsSoonAsARunningRequestGivesItsPermitBack()
    {
        var clock = new SteppingTimerClock(Start);
        using var gate = new Argon2idGate(1, 1, clock);
        var refusal = new RecordingCapacityRefusal();
        var first = new BlockingWork();
        var second = new BlockingWork();
        var behavior = new Argon2idGateBehavior<GatedProbe, ErrorOr<Success>>(gate, refusal);

        var running = behavior.Handle(new GatedProbe(), _ => first.RunAsync(), CancellationToken.None);
        var waiting = behavior.Handle(new GatedProbe(), _ => second.RunAsync(), CancellationToken.None);
        second.Started.Should().Be(0);

        first.Release();
        (await running.WaitAsync(TimeSpan.FromSeconds(30))).IsError.Should().BeFalse();
        await second.HasStarted.WaitAsync(TimeSpan.FromSeconds(30));
        second.Release();

        (await waiting.WaitAsync(TimeSpan.FromSeconds(30))).IsError.Should().BeFalse();
        refusal.Refusals.Should().Be(0);
    }

    [Fact]
    public async Task ACallerWhoLeavesWhileWaiting_IsACancellation_NeverARefusal_EvenAsTheSecondEnds()
    {
        var clock = new SteppingTimerClock(Start);
        using var gate = new Argon2idGate(1, 1, clock);
        var refusal = new RecordingCapacityRefusal();
        var holder = new BlockingWork();
        var behavior = new Argon2idGateBehavior<GatedProbe, ErrorOr<Success>>(gate, refusal);
        _ = behavior.Handle(new GatedProbe(), _ => holder.RunAsync(), CancellationToken.None);

        using var leaving = new CancellationTokenSource();
        var waiting = behavior.Handle(new GatedProbe(), _ => Task.FromResult<ErrorOr<Success>>(Result.Success), leaving.Token);
        leaving.Cancel();
        clock.Advance(Argon2idGate.MaxWait);

        await FluentActions.Awaiting(() => waiting.WaitAsync(TimeSpan.FromSeconds(30)))
            .Should().ThrowAsync<OperationCanceledException>();
        refusal.Refusals.Should().Be(0);
        refusal.CallersWhoLeft.Should().Be(1, "the API is told that nothing of the request was checked (F8)");
        holder.Release();
    }

    #endregion

    #region The behavior

    [Fact]
    public async Task AHandlerThatThrows_GivesItsPermitBack()
    {
        using var gate = new Argon2idGate(1, 1, TimeProvider.System);
        var refusal = new RecordingCapacityRefusal();
        var behavior = new Argon2idGateBehavior<GatedProbe, ErrorOr<Success>>(gate, refusal);

        await FluentActions.Awaiting(() => behavior.Handle(
                new GatedProbe(), _ => throw new InvalidOperationException("the handler failed"), CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>();

        using var next = await gate.TryEnterAsync(CancellationToken.None);
        next.Should().NotBeNull("the one permit came back when its handler threw");
        refusal.Refusals.Should().Be(0);
    }

    [Fact]
    public async Task AHandlerThatReturns_GivesItsPermitBack()
    {
        using var gate = new Argon2idGate(1, 1, TimeProvider.System);
        var behavior = new Argon2idGateBehavior<GatedProbe, ErrorOr<Success>>(gate, new RecordingCapacityRefusal());

        for (var request = 0; request < 3; request++)
        {
            (await behavior.Handle(new GatedProbe(), _ => Task.FromResult<ErrorOr<Success>>(Result.Success), CancellationToken.None))
                .IsError.Should().BeFalse();
        }

        using var next = await gate.TryEnterAsync(CancellationToken.None);
        next.Should().NotBeNull();
    }

    [Fact]
    public async Task TheContainer_BuildsTheBehaviorForMarkedRequestsOnly()
    {
        var clock = new SteppingTimerClock(Start);
        using var gate = new Argon2idGate(1, 1, clock);
        var refusal = new RecordingCapacityRefusal();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IArgon2idGate>(gate);
        services.AddSingleton<ICapacityRefusal>(refusal);
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssemblyContaining<IArgon2idGate>();
            cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(Argon2idGateBehavior<,>));
        });
        var handler = new ProbeHandler();
        services.AddSingleton<IRequestHandler<GatedProbe, ErrorOr<Success>>>(handler);
        services.AddSingleton<IRequestHandler<UngatedProbe, ErrorOr<Success>>>(handler);
        await using var provider = services.BuildServiceProvider();

        provider.GetServices<IPipelineBehavior<GatedProbe, ErrorOr<Success>>>()
            .Should().ContainSingle(behavior => behavior is Argon2idGateBehavior<GatedProbe, ErrorOr<Success>>);
        provider.GetServices<IPipelineBehavior<UngatedProbe, ErrorOr<Success>>>()
            .Should().NotContain(behavior => behavior.GetType().IsGenericType
                && behavior.GetType().GetGenericTypeDefinition() == typeof(Argon2idGateBehavior<,>));

        // Every permit held, and the queue full: a marked request is refused at once, an unmarked one runs.
        using var held = await gate.TryEnterAsync(CancellationToken.None);
        var queued = Enumerable.Range(0, gate.QueueLimit).Select(_ => gate.TryEnterAsync(CancellationToken.None).AsTask()).ToList();
        var sender = provider.GetRequiredService<ISender>();

        (await sender.Send(new GatedProbe()).WaitAsync(TimeSpan.FromSeconds(30))).FirstError.Code
            .Should().Be(UserErrors.AccountLockedUntil(null).Code, "past the queue, refused at once");
        (await sender.Send(new UngatedProbe()).WaitAsync(TimeSpan.FromSeconds(30))).IsError.Should().BeFalse();
        handler.Handled.Should().Equal(typeof(UngatedProbe));
        refusal.Refusals.Should().Be(1);

        clock.Advance(Argon2idGate.MaxWait);
        (await Task.WhenAll(queued).WaitAsync(TimeSpan.FromSeconds(30))).Should().AllSatisfy(permit => permit.Should().BeNull());
    }

    [Fact]
    public void TheBehavior_IsRegisteredLast_AfterTheBotCheck()
    {
        var program = File.ReadAllText(Path.Combine(SolutionDirectory(), "Auth_API", "Program.cs"));

        static int Registration(string program, string behavior)
        {
            var match = Regex.Match(
                program,
                $@"^[ \t]*cfg\.AddBehavior\(typeof\(IPipelineBehavior<,>\),\s*typeof\(Auth\.Application\.Behaviors\.{behavior}<,>\)\);",
                RegexOptions.Multiline);
            return match.Success ? match.Index : -1;
        }

        var botDefense = Registration(program, "BotDefenseBehavior");
        var breachCheck = Registration(program, "PasswordBreachCheckBehavior");
        var gate = Registration(program, "Argon2idGateBehavior");

        botDefense.Should().BeGreaterThan(0, "the bot check is registered");
        breachCheck.Should().BeGreaterThan(botDefense, "F1: the breach corpus is asked after the bot check");
        gate.Should().BeGreaterThan(breachCheck,
            "the permit is held for the handler alone, never while the bot check or the breach corpus is asked");
        Regex.Matches(program, @"(?m)^[ \t]*cfg\.AddBehavior\(").Cast<System.Text.RegularExpressions.Match>().Max(match => match.Index).Should().Be(gate,
            "nothing runs between the permit and the handler");
    }

    [Fact]
    public void TheGate_IsSizedFromTheMachine_AndWritesItsLine_AtStartup()
    {
        var program = File.ReadAllText(Path.Combine(SolutionDirectory(), "Auth_API", "Program.cs"));

        program.Should().MatchRegex(
            @"(?m)^var argon2idGate = Argon2idGate\.ForThisMachine\(passwordSettings\.Argon2Parallelism, TimeProvider\.System\);\r?$",
            "F2: sized by the processors and the parallelism the hasher is built with");
        program.Should().MatchRegex(@"(?m)^argon2idGate\.WriteStartupLine\(Log\.Logger\);\r?$");
        program.Should().MatchRegex(@"(?m)^builder\.Services\.AddSingleton<IArgon2idGate>\(argon2idGate\);\r?$");
        // F5: the request's own refusal. As a singleton every response after the first refusal would be the gate's
        // 429; as transient the filter would read a fresh one, and the refusal would surface as "account locked".
        program.Should().MatchRegex(@"(?m)^builder\.Services\.AddScoped<CapacityRefusal>\(\);\r?$");
        program.Should().MatchRegex(@"(?m)^builder\.Services\.AddScoped<ICapacityRefusal>\(sp => sp\.GetRequiredService<CapacityRefusal>\(\)\);\r?$");
    }

    #endregion

    private static object? ScalarOf(LogEvent line, string property) =>
        ((ScalarValue)line.Properties[property]).Value;

    private static string SolutionDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Auth.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Auth.sln not found above the test output directory.");
    }

    public sealed record GatedProbe : IRequest<ErrorOr<Success>>, IArgon2idWork;

    public sealed record UngatedProbe : IRequest<ErrorOr<Success>>;

    private sealed class ProbeHandler : IRequestHandler<GatedProbe, ErrorOr<Success>>, IRequestHandler<UngatedProbe, ErrorOr<Success>>
    {
        public System.Collections.Concurrent.ConcurrentQueue<Type> Handled { get; } = new();

        public Task<ErrorOr<Success>> Handle(GatedProbe request, CancellationToken cancellationToken)
        {
            Handled.Enqueue(typeof(GatedProbe));
            return Task.FromResult<ErrorOr<Success>>(Result.Success);
        }

        public Task<ErrorOr<Success>> Handle(UngatedProbe request, CancellationToken cancellationToken)
        {
            Handled.Enqueue(typeof(UngatedProbe));
            return Task.FromResult<ErrorOr<Success>>(Result.Success);
        }
    }

    /// <summary>Work that runs until the test releases it, counting who is in it.</summary>
    private sealed class BlockingWork
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _running;
        private int _entered;

        public int Running => Volatile.Read(ref _running);

        public int Started => Volatile.Read(ref _entered);

        public Task HasStarted => _started.Task;

        public void Release() => _release.TrySetResult();

        public async Task<ErrorOr<Success>> RunAsync()
        {
            Interlocked.Increment(ref _entered);
            Interlocked.Increment(ref _running);
            _started.TrySetResult();
            try
            {
                await _release.Task;
                return Result.Success;
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }
    }

    private sealed class Collect : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
