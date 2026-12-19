using Auth.Shared.Diagnostics;
using Serilog;

namespace API_Gateway;

/// <summary>
/// Runs a startup step of the API Gateway that is allowed to abort the process, and makes sure the reason
/// reaches the gateway's log file before it does (OI-332 PR 2, <see cref="StartupSteps"/>).
/// </summary>
/// <remarks>
/// The gateway's only try/catch wraps <c>app.Run()</c>, so a refusal thrown before the host is built would
/// leave its log empty. Every step before the host is built runs here: one Fatal line, flushed, names the
/// step and carries the refusal's own message.
/// </remarks>
public static class StartupStep
{
    public static void Run(string description, Action step) => StartupSteps.Run(description, step, WriteFatal);

    private static void WriteFatal(Exception exception, string step)
    {
        Log.Fatal(exception, "Startup aborted during: {Step}", step);
        Log.CloseAndFlush();
    }
}
