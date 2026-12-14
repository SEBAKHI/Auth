namespace Auth_API.Common;

/// <summary>
/// The report headers API versioning adds to a response inside MVC (<c>ReportApiVersions</c>), and
/// the one way to take them off an answer that must match one given before MVC runs, such as the
/// blacklist's 401 or the rate limiter's 429: those headers alone would tell the two answers apart.
/// </summary>
/// <remarks>
/// Call it from a resource filter: its start callback is then registered before the versioning
/// filter's and, the response's start callbacks running last-registered first, runs after it.
/// </remarks>
public static class ApiVersionReportHeaders
{
    private static readonly string[] Names = ["api-supported-versions", "api-deprecated-versions"];

    /// <summary>
    /// Removes the report headers when <paramref name="response"/> starts, if
    /// <paramref name="remove"/> then says so.
    /// </summary>
    public static void RemoveWhenStarting(HttpResponse response, Func<bool> remove) =>
        response.OnStarting(() =>
        {
            if (remove())
            {
                foreach (var name in Names)
                {
                    response.Headers.Remove(name);
                }
            }

            return Task.CompletedTask;
        });
}
