using Auth.Shared.Diagnostics;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Auth_API.Tests.Configuration;

/// <summary>The tests that swap Serilog's static logger, run alone so no other test writes into their sink.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class StaticSerilogLogCollection
{
    public const string Name = "Serilog's static logger";
}

/// <summary>
/// Review of #234 (R2-1): what a failed startup step does, not only where the steps sit
/// (<c>StartupStepCoverageTests</c>). <see cref="StartupSteps.Run"/> hands the writer the same exception and the
/// step's name, rethrows that same exception, and writes nothing when the step succeeds; the API Gateway's writer
/// is one Fatal line, flushed before the process ends. Deliberate breaks: <c>Run</c> without its writer call;
/// the exception swallowed; red.
/// </summary>
[Collection(StaticSerilogLogCollection.Name)]
public sealed class StartupStepsBehaviourTests
{
    [Fact]
    public void AFailedStep_IsWrittenWithItsName_AndTheSameExceptionGoesOn()
    {
        var failure = new InvalidOperationException("Refusing to start: a reason.");
        (Exception Exception, string Step)? written = null;

        var run = () => StartupSteps.Run("edge trust", () => throw failure, (exception, step) => written = (exception, step));

        run.Should().Throw<InvalidOperationException>().Which.Should().BeSameAs(failure, "the host stops on the step's own refusal");
        written.Should().NotBeNull();
        written!.Value.Exception.Should().BeSameAs(failure);
        written.Value.Step.Should().Be("edge trust");
    }

    [Fact]
    public void AStepThatSucceeds_IsNotWritten()
    {
        var ran = false;
        var written = false;

        StartupSteps.Run("edge trust", () => ran = true, (_, _) => written = true);

        ran.Should().BeTrue();
        written.Should().BeFalse();
    }

    [Fact]
    public void TheGatewaysStep_WritesOneFatalLine_AndFlushesTheLog()
    {
        var sink = new Collect();
        var logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();
        var previous = Log.Logger;
        Log.Logger = logger;
        try
        {
            var failure = new InvalidOperationException("Refusing to start: a reason.");

            var run = () => API_Gateway.StartupStep.Run("edge trust", () => throw failure);

            run.Should().Throw<InvalidOperationException>().Which.Should().BeSameAs(failure);
            var line = sink.Events.Where(e => e.MessageTemplate.Text == "Startup aborted during: {Step}")
                .Should().ContainSingle().Which;
            line.Level.Should().Be(LogEventLevel.Fatal);
            line.Properties["Step"].ToString().Should().Be("\"edge trust\"");
            line.Exception.Should().BeSameAs(failure);
            Log.Logger.Should().NotBeSameAs(logger,
                "CloseAndFlush closes the logger, so the line reaches the file before the process ends");
        }
        finally
        {
            Log.Logger = previous;
        }
    }

    private sealed class Collect : ILogEventSink
    {
        private readonly List<LogEvent> _events = [];

        public IReadOnlyList<LogEvent> Events
        {
            get
            {
                lock (_events)
                {
                    return _events.ToArray();
                }
            }
        }

        public void Emit(LogEvent logEvent)
        {
            lock (_events)
            {
                _events.Add(logEvent);
            }
        }
    }
}
