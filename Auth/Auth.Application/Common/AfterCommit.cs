namespace Auth.Application.Common;

/// <summary>
/// A step that follows an act's transaction (OI-114). The transaction is the act: once it has committed, the
/// answer says what it did, and nothing that comes after can fail it. A step that fails is one line at Error with
/// the person's id, and the steps after it still run.
/// </summary>
/// <remarks>
/// Give such a step no token a client can cancel. A cancelled one is then a failure like any other (a command
/// that ran out of time), so it is not let through here either.
/// </remarks>
public static class AfterCommit
{
    /// <param name="logger">The act's own logger.</param>
    /// <param name="userId">The person the act was about; null when it was about an application.</param>
    /// <param name="step">What the step does, for the line that says it failed.</param>
    /// <param name="run">The step.</param>
    public static Task RunAsync(ILogger logger, Guid? userId, string step, Func<Task> run) =>
        RunAsync(logger, userId, step, async () => { await run(); return true; }, whenItFails: false);

    /// <inheritdoc cref="RunAsync(ILogger, Guid?, string, Func{Task})"/>
    /// <param name="logger">The act's own logger.</param>
    /// <param name="userId">The person the act was about; null when it was about an application.</param>
    /// <param name="step">What the step does, for the line that says it failed.</param>
    /// <param name="run">The step.</param>
    /// <param name="whenItFails">What the steps after it go on with when it failed.</param>
    public static async Task<T> RunAsync<T>(
        ILogger logger, Guid? userId, string step, Func<Task<T>> run, T whenItFails)
    {
        try
        {
            return await run();
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "The act of user {UserId} was saved, but a step after it failed and is not repeated: {Step}",
                userId, step);
            return whenItFails;
        }
    }
}
