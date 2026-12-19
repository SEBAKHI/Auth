namespace Auth.Shared.Diagnostics;

/// <summary>
/// Runs one step of a host's startup that may stop the boot, and hands its failure to the host's own writer
/// before the exception leaves (OI-332 PR 2).
/// </summary>
/// <remarks>
/// <para>
/// A host's own try/catch wraps only <c>app.Run()</c>, so a refusal thrown while the builder is still being
/// assembled dies before the host's logging ever writes it. Under IIS that surfaces as a bare
/// "HTTP Error 500.30" page and an empty application log. Each host passes its writer, a Fatal line in its
/// own log, flushed, so the reason lands in the file the operator is already reading.
/// </para>
/// <para>
/// Stateless: the writer comes with every call, so no host's logger is held here, and this project needs no
/// logging package of its own. Each host wraps this in its own <c>StartupStep.Run</c>.
/// </para>
/// </remarks>
public static class StartupSteps
{
    /// <summary>
    /// Runs <paramref name="step"/>. When it throws, <paramref name="writeFailure"/> gets the exception and
    /// <paramref name="description"/> first, and the exception is then rethrown unchanged.
    /// </summary>
    public static void Run(string description, Action step, Action<Exception, string> writeFailure)
    {
        try
        {
            step();
        }
        catch (Exception exception)
        {
            writeFailure(exception, description);
            throw;
        }
    }
}
