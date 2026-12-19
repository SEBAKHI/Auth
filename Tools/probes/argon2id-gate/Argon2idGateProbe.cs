#:sdk Microsoft.NET.Sdk.Web
#:project ../../../Auth/Auth_API/Auth_API.csproj
#:property TargetFramework=net10.0
#:property ServerGarbageCollection=true
#:property PublishAot=false
// OI-329 T7: the Argon2id gate measured on this machine with the real hasher, the real gate and the real behaviors.
// Not a test: it measures time, so CI neither builds nor runs it. A file-based program: README.md says how to run it.
//
//   login <gate|nogate> <workers> <seconds> <connection string>
//     Each worker sends one sign-in-shaped request after another: three reads of a throwaway database (the account,
//     its lock state, the source's recent failures), one Argon2id verification at the API's parameters, and one insert
//     (the failure recorded). "gate" sends each through Argon2idGateBehavior, so the permit is held through the reads.
//
//   breach <before|inside> <login workers> <breach workers> <seconds> <connection string>
//     The sign-in workers as above, through the gate, beside workers that complete a registration with a right code
//     and a breached password, against a breach service that takes 500 ms. "before" asks the service as the API does
//     (PasswordBreachCheckBehavior, then the gate); "inside" asks it inside the permit, as before OI-329's fix F1.
using System.Collections.Concurrent;
using System.Diagnostics;
using Auth.Application.Behaviors;
using Auth.Application.Common.Argon2id;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Application.Security;
using Auth.Infrastructure.Authentication;
using Auth_API.Common.RateLimiting;
using Dapper;
using ErrorOr;
using MediatR;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

// Enough threads that an uncapped run is limited by the processors, not by thread injection.
ThreadPool.SetMinThreads(256, 256);

var mode = args[0];
var settings = new PasswordSettings();
var hasher = new CountingHasher(new Argon2PasswordHasher(Options.Create(settings)));
var stored = hasher.Inner.HashPassword("the person's own password");
using var gate = Argon2idGate.ForThisMachine(settings.Argon2Parallelism, TimeProvider.System);
var refusal = new CountingRefusal();

string connectionString;
int loginWorkers, breachWorkers = 0, seconds;
bool gated = true, breachBefore = true;
switch (mode)
{
    case "login":
        gated = args[1] switch { "gate" => true, "nogate" => false, _ => throw new ArgumentException("gate or nogate") };
        (loginWorkers, seconds, connectionString) = (int.Parse(args[2]), int.Parse(args[3]), args[4]);
        break;
    case "breach":
        breachBefore = args[1] switch { "before" => true, "inside" => false, _ => throw new ArgumentException("before or inside") };
        (loginWorkers, breachWorkers, seconds, connectionString) = (int.Parse(args[2]), int.Parse(args[3]), int.Parse(args[4]), args[5]);
        break;
    default:
        throw new ArgumentException("login or breach");
}

await using (var connection = new SqlConnection(connectionString))
{
    await connection.ExecuteAsync("TRUNCATE TABLE dbo.Attempts; DELETE dbo.Accounts;");
    await connection.ExecuteAsync(
        "INSERT dbo.Accounts (NormalizedEmail, PasswordHash, FailedAttempts) VALUES (@Email, @Hash, 0)",
        Enumerable.Range(0, 1000).Select(i => new { Email = $"PERSON{i}@EXAMPLE.COM", Hash = stored }));
}

var loginBehavior = new Argon2idGateBehavior<SignInShaped, ErrorOr<Success>>(gate, refusal);
var breachSettings = new PasswordSettings
{
    BreachedPasswordCheck = new BreachedPasswordCheckSettings { Enabled = true, Mode = BreachAction.Enforce, RejectThreshold = 1 },
};
var breachStats = new BreachStats();

async Task<ErrorOr<Success>> SignInAsync(int worker)
{
    var email = $"PERSON{worker % 1000}@EXAMPLE.COM";
    const string source = "203.0.113.7";
    await using var connection = new SqlConnection(connectionString);
    await connection.OpenAsync();
    var hash = await connection.ExecuteScalarAsync<string>(
        "SELECT PasswordHash FROM dbo.Accounts WHERE NormalizedEmail = @email", new { email });
    await connection.ExecuteScalarAsync<int>(
        "SELECT FailedAttempts FROM dbo.Accounts WHERE NormalizedEmail = @email", new { email });
    await connection.ExecuteScalarAsync<int>(
        "SELECT COUNT(*) FROM dbo.Attempts WHERE Source = @source AND At > DATEADD(MINUTE, -15, SYSUTCDATETIME())", new { source });
    var right = hasher.VerifyPassword("a wrong password", hash!);
    await connection.ExecuteAsync(
        "INSERT dbo.Attempts (Email, Source, At, Succeeded) VALUES (@email, @source, SYSUTCDATETIME(), @right)",
        new { email, source, right });
    return Result.Success;
}

// One registration completion with a right code and a breached password: the request's own evaluator (scoped), the
// breach behavior and the gate in the order the mode names, and a handler that evaluates, as CompleteRegistration's does.
async Task<ErrorOr<Success>> CompleteRegistrationAsync()
{
    var request = new RegistrationShaped("a breached new password");
    var evaluator = new PasswordBreachEvaluator(
        new SlowBreachService(request, breachStats), new PasswordWarningContext(), new Snapshot(breachSettings),
        NullLogger<PasswordBreachEvaluator>.Instance);
    var breach = new PasswordBreachCheckBehavior<RegistrationShaped, ErrorOr<Success>>(evaluator);
    var permitted = new Argon2idGateBehavior<RegistrationShaped, ErrorOr<Success>>(gate, refusal);
    RequestHandlerDelegate<ErrorOr<Success>> handler = async _ => await evaluator.EvaluateAsync(request.Password, CancellationToken.None);

    return breachBefore
        ? await breach.Handle(request, _ => permitted.Handle(request, _ => request.Holding(handler), CancellationToken.None), CancellationToken.None)
        : await permitted.Handle(request, _ => request.Holding(_ => breach.Handle(request, handler, CancellationToken.None)), CancellationToken.None);
}

var warmup = TimeSpan.FromSeconds(3);
var measured = TimeSpan.FromSeconds(seconds);
var clock = Stopwatch.StartNew();
using var stop = new CancellationTokenSource();
var latencies = new ConcurrentQueue<double>();
long loginRefusedInWindow = 0, breachDoneInWindow = 0, breachRefusedInWindow = 0;
long peakManaged = 0;

bool InWindow(TimeSpan started, TimeSpan ended) => started >= warmup && ended <= warmup + measured;

async Task LoginWorkerAsync(int id)
{
    while (!stop.IsCancellationRequested)
    {
        var started = clock.Elapsed;
        var result = gated
            ? await loginBehavior.Handle(new SignInShaped(), _ => SignInAsync(id), CancellationToken.None)
            : await SignInAsync(id);
        var ended = clock.Elapsed;
        if (InWindow(started, ended))
        {
            if (result.IsError)
            {
                Interlocked.Increment(ref loginRefusedInWindow);
            }
            else
            {
                latencies.Enqueue((ended - started).TotalMilliseconds);
            }
        }

        // A refused request waits the second its Retry-After names, as a client does.
        if (result.IsError)
        {
            await Task.Delay(gate.RetryAfter);
        }
    }
}

async Task BreachWorkerAsync()
{
    while (!stop.IsCancellationRequested)
    {
        var started = clock.Elapsed;
        var result = await CompleteRegistrationAsync();
        var ended = clock.Elapsed;
        if (InWindow(started, ended))
        {
            Interlocked.Increment(ref result.IsError && result.FirstError.Code == "refused" ? ref breachRefusedInWindow : ref breachDoneInWindow);
        }

        if (result.IsError && result.FirstError.Code == "refused")
        {
            await Task.Delay(gate.RetryAfter);
        }
    }
}

var sampler = Task.Run(async () =>
{
    while (!stop.IsCancellationRequested)
    {
        var managed = GC.GetTotalMemory(false);
        if (managed > Interlocked.Read(ref peakManaged))
        {
            Interlocked.Exchange(ref peakManaged, managed);
        }

        await Task.Delay(10);
    }
});

var running = Enumerable.Range(0, loginWorkers).Select(id => Task.Run(() => LoginWorkerAsync(id)))
    .Concat(Enumerable.Range(0, breachWorkers).Select(_ => Task.Run(BreachWorkerAsync)))
    .ToList();
await Task.Delay(warmup);
var checksAtStart = hasher.Completed;
await Task.Delay(measured);
var checksAtEnd = hasher.Completed;
stop.Cancel();
await Task.WhenAll(running);
await sampler;

var sorted = latencies.OrderBy(value => value).ToArray();
double Percentile(double p) => sorted.Length == 0 ? 0 : sorted[Math.Min(sorted.Length - 1, (int)(p * sorted.Length))];
Console.WriteLine(
    $"mode={string.Join(' ', args.Take(mode == "login" ? 3 : 4))} processors={Environment.ProcessorCount} permits={gate.PermitLimit} "
    + $"queue={gate.QueueLimit} serverGC={System.Runtime.GCSettings.IsServerGC} seconds={seconds} "
    + $"checks/s={(checksAtEnd - checksAtStart) / measured.TotalSeconds:F1} maxInFlight={hasher.MaxInFlight} "
    + $"loginRefused={loginRefusedInWindow} p50ms={Percentile(0.50):F0} p95ms={Percentile(0.95):F0} p99ms={Percentile(0.99):F0} "
    + (breachWorkers > 0
        ? $"breach/s={breachDoneInWindow / measured.TotalSeconds:F1} breachRefused={breachRefusedInWindow} "
          + $"serviceCalls={breachStats.Calls} serviceCallsHoldingAPermit={breachStats.CallsHoldingAPermit} "
        : "")
    + $"peakManagedMiB={peakManaged / (1024 * 1024)} peakWorkingSetMiB={Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024)}");

public sealed record SignInShaped : IRequest<ErrorOr<Success>>, IArgon2idWork;

/// <summary>A registration completion: marked for both behaviors, and knowing whether it holds a permit now.</summary>
public sealed class RegistrationShaped(string password) : IRequest<ErrorOr<Success>>, IArgon2idWork, ICandidatePasswordRequest
{
    private int _holding;

    public string Password { get; } = password;

    public bool HoldsAPermit => Volatile.Read(ref _holding) > 0;

    string? ICandidatePasswordRequest.CandidatePassword => Password;

    /// <summary>Runs <paramref name="inner"/> as the work the gate let in: the permit is held while it runs.</summary>
    public async Task<ErrorOr<Success>> Holding(RequestHandlerDelegate<ErrorOr<Success>> inner)
    {
        Interlocked.Increment(ref _holding);
        try
        {
            return await inner(CancellationToken.None);
        }
        finally
        {
            Interlocked.Decrement(ref _holding);
        }
    }
}

public sealed class BreachStats
{
    private long _calls;
    private long _callsHoldingAPermit;

    public long Calls => Interlocked.Read(ref _calls);

    public long CallsHoldingAPermit => Interlocked.Read(ref _callsHoldingAPermit);

    public void Called(bool holdingAPermit)
    {
        Interlocked.Increment(ref _calls);
        if (holdingAPermit)
        {
            Interlocked.Increment(ref _callsHoldingAPermit);
        }
    }
}

/// <summary>The range service of one request: 500 ms, then a count that says the password is breached.</summary>
public sealed class SlowBreachService(RegistrationShaped request, BreachStats stats) : IBreachedPasswordChecker
{
    public async Task<int> GetBreachCountAsync(string password, CancellationToken cancellationToken)
    {
        stats.Called(request.HoldsAPermit);
        await Task.Delay(500, cancellationToken);
        return 42;
    }
}

public sealed class Snapshot(PasswordSettings value) : IOptionsSnapshot<PasswordSettings>
{
    public PasswordSettings Value { get; } = value;

    public PasswordSettings Get(string? name) => Value;
}

/// <summary>The real hasher, counting the verifications in flight and done.</summary>
public sealed class CountingHasher(IPasswordHasher inner) : IPasswordHasher
{
    private long _completed;
    private int _inFlight;
    private int _maxInFlight;

    public IPasswordHasher Inner => inner;

    public long Completed => Interlocked.Read(ref _completed);

    public int MaxInFlight => Volatile.Read(ref _maxInFlight);

    public string HashPassword(string password) => inner.HashPassword(password);

    public bool NeedsRehash(string storedHash) => inner.NeedsRehash(storedHash);

    public bool VerifyPassword(string password, string storedHash)
    {
        var now = Interlocked.Increment(ref _inFlight);
        int seen;
        while (now > (seen = Volatile.Read(ref _maxInFlight)) && Interlocked.CompareExchange(ref _maxInFlight, now, seen) != seen)
        {
        }

        try
        {
            return inner.VerifyPassword(password, storedHash);
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
            Interlocked.Increment(ref _completed);
        }
    }
}

public sealed class CountingRefusal : ICapacityRefusal
{
    public Error Refuse(string limiter, TimeSpan retryAfter) => Error.Failure("refused");
}
