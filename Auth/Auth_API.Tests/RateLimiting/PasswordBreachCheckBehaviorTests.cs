using Auth.Application.Behaviors;
using Auth.Application.Common.Argon2id;
using Auth.Application.Configuration;
using Auth.Application.Features.Authentication.ChangePassword;
using Auth.Application.Features.Authentication.CompleteRegistration;
using Auth.Application.Features.Authentication.ResetPassword;
using Auth.Application.Features.Organizations.RegisterWithInvitation;
using Auth.Application.Features.Users.CreateUser;
using Auth.Application.Interfaces;
using Auth.Application.Security;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Helpers;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-329 F1: a password-setting request asks the breach corpus before it takes an Argon2id permit, so no permit is
/// held while that outside service answers; the handler decides from the kept answer, with no second call. Through a
/// real container, with the two behaviors in Program.cs's order.
/// </summary>
/// <remarks>
/// Deliberate break, verified red: the prefetch doing nothing, so the handler's own evaluation asks the service
/// inside the permit.
/// </remarks>
public sealed class PasswordBreachCheckBehaviorTests
{
    private const string Password = "a long new password";

    [Fact]
    public async Task WhileTheServiceAnswers_TheRequestHoldsNoPermit_AndItsHandlerAsksNoSecondTime()
    {
        var clock = new SteppingTimerClock(new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero));
        using var gate = new Argon2idGate(1, 1, clock);
        var checker = new BlockingChecker();
        await using var provider = Pipeline(gate, checker);
        using var scope = provider.CreateScope();

        var request = scope.ServiceProvider.GetRequiredService<ISender>().Send(new SettingAPassword(Password));
        await checker.Asked.WaitAsync(TimeSpan.FromSeconds(30));

        // A free permit is given at once: an ask still pending would mean the waiting request holds it.
        var ask = gate.TryEnterAsync(CancellationToken.None).AsTask();
        ask.IsCompletedSuccessfully.Should().BeTrue("the request waiting on the breach service holds none of the gate's one permit");
        (await ask)?.Dispose();

        checker.Answer(breaches: 0);
        (await request.WaitAsync(TimeSpan.FromSeconds(30))).IsError.Should().BeFalse();
        checker.Calls.Should().Be(1, "the handler's own evaluation read the kept answer");
    }

    [Fact]
    public async Task ABreachedPassword_IsRefusedByTheHandler_AsBefore()
    {
        using var gate = new Argon2idGate(1, 1, TimeProvider.System);
        var checker = new BlockingChecker();
        checker.Answer(breaches: 42);
        await using var provider = Pipeline(gate, checker);
        using var scope = provider.CreateScope();

        var result = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new SettingAPassword(Password));

        result.FirstError.Should().Be(Auth.Domain.Errors.UserErrors.PasswordBreached);
        checker.Calls.Should().Be(1);
    }

    [Fact]
    public async Task ARequestThatSetsNoPassword_AsksNothing()
    {
        using var gate = new Argon2idGate(1, 1, TimeProvider.System);
        var checker = new BlockingChecker();
        await using var provider = Pipeline(gate, checker);
        using var scope = provider.CreateScope();

        (await scope.ServiceProvider.GetRequiredService<ISender>().Send(new SettingAPassword(null))).IsError.Should().BeFalse();

        checker.Calls.Should().Be(0);
    }

    [Fact]
    public void TheContainer_BuildsTheBehaviorForMarkedRequestsOnly()
    {
        using var gate = new Argon2idGate(1, 1, TimeProvider.System);
        using var provider = Pipeline(gate, new BlockingChecker());

        provider.GetServices<IPipelineBehavior<SettingAPassword, ErrorOr<Success>>>()
            .Should().ContainSingle(behavior => behavior is PasswordBreachCheckBehavior<SettingAPassword, ErrorOr<Success>>);
        provider.GetServices<IPipelineBehavior<Argon2idGateTests.GatedProbe, ErrorOr<Success>>>()
            .Should().NotContain(behavior => behavior.GetType().IsGenericType
                && behavior.GetType().GetGenericTypeDefinition() == typeof(PasswordBreachCheckBehavior<,>));
    }

    /// <summary>Each of the five commands names the password its handler checks, and none when a sign-up sends none.</summary>
    [Fact]
    public void EachPasswordSettingCommand_NamesThePasswordItsHandlerChecks()
    {
        static string? Candidate(object command) => ((ICandidatePasswordRequest)command).CandidatePassword;

        Candidate(new ChangePasswordCommand(Guid.NewGuid(), "the current one", Password)).Should().Be(Password);
        Candidate(new ResetPasswordCommand("a-link", Password)).Should().Be(Password);
        Candidate(new CreateUserCommand("a@example.com", Password, "A", "B")).Should().Be(Password);
        Candidate(new CompleteRegistrationCommand("a-pending-id", "123456", Password, null, null, null, false, false, null, null, null))
            .Should().Be(Password);
        Candidate(new CompleteRegistrationCommand("a-pending-id", "123456", "   ", null, null, null, false, false, null, null, null))
            .Should().BeNull("a sign-up that sends no password has none checked");
        Candidate(new RegisterWithInvitationCommand("a-token", Password, "A", "B")).Should().Be(Password);
        Candidate(new RegisterWithInvitationCommand("a-token", null, "A", "B")).Should().BeNull();
    }

    private static ServiceProvider Pipeline(Argon2idGate gate, BlockingChecker checker)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IArgon2idGate>(gate);
        services.AddSingleton<ICapacityRefusal>(new RecordingCapacityRefusal());
        services.AddSingleton<IBreachedPasswordChecker>(checker);
        services.AddScoped<IPasswordWarningContext, PasswordWarningContext>();
        services.Configure<PasswordSettings>(settings => settings.BreachedPasswordCheck = new BreachedPasswordCheckSettings
        {
            Enabled = true,
            Mode = BreachAction.Enforce,
            RejectThreshold = 1,
        });
        services.AddScoped<IPasswordBreachEvaluator, PasswordBreachEvaluator>();
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssemblyContaining<IArgon2idGate>();
            // As Program.cs orders them: the breach corpus first, the permit last.
            cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(PasswordBreachCheckBehavior<,>));
            cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(Argon2idGateBehavior<,>));
        });
        services.AddTransient<IRequestHandler<SettingAPassword, ErrorOr<Success>>, SettingAPasswordHandler>();
        return services.BuildServiceProvider();
    }

    public sealed record SettingAPassword(string? Password) : IRequest<ErrorOr<Success>>, IArgon2idWork, ICandidatePasswordRequest
    {
        string? ICandidatePasswordRequest.CandidatePassword => Password;
    }

    /// <summary>What the five handlers do with the evaluator: evaluate the password at their usual place.</summary>
    private sealed class SettingAPasswordHandler(IPasswordBreachEvaluator evaluator) : IRequestHandler<SettingAPassword, ErrorOr<Success>>
    {
        public async Task<ErrorOr<Success>> Handle(SettingAPassword request, CancellationToken cancellationToken) =>
            request.Password is { } password ? await evaluator.EvaluateAsync(password, cancellationToken) : Result.Success;
    }

    /// <summary>The range service, answering only when the test says so.</summary>
    private sealed class BlockingChecker : IBreachedPasswordChecker
    {
        private readonly TaskCompletionSource<int> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task Asked => _asked.Task;

        public void Answer(int breaches) => _answer.TrySetResult(breaches);

        public async Task<int> GetBreachCountAsync(string password, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            _asked.TrySetResult();
            return await _answer.Task.WaitAsync(cancellationToken);
        }
    }
}
