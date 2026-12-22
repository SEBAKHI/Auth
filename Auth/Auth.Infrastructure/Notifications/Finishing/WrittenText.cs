namespace Auth.Infrastructure.Notifications.Finishing;

/// <summary>
/// A template and its layout as an administrator wrote them. An error or a log line names only what stands in
/// them: a tag, an attribute or a host that does not was built from a value of the message.
/// </summary>
internal sealed class WrittenText(params string?[] parts)
{
    /// <summary>The length a host may have on the internet.</summary>
    private const int MostOfAHost = 253;

    public string Name(string name) => Has(name) ? name : "?";

    /// <summary>The end of the host that was written, without the names in front of it that were not; empty when none was.</summary>
    public string Host(string? host)
    {
        // A longer one is no host, and was not written by hand.
        var rest = host is { Length: <= MostOfAHost } ? host : string.Empty;
        while (rest.Contains('.'))
        {
            if (Has(rest))
            {
                return rest;
            }

            rest = rest[(rest.IndexOf('.') + 1)..];
        }

        return string.Empty;
    }

    private bool Has(string text) => parts.Any(part => part?.Contains(text, StringComparison.OrdinalIgnoreCase) == true);
}
