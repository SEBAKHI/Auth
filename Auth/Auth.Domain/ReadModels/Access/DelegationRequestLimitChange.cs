namespace Auth.Domain.ReadModels.Access;

/// <summary>
/// What one write of an open pair's rate limit found and left (OI-309), read in the statement that
/// wrote it, so the audit's before and after are exact under a race.
/// </summary>
/// <remarks>Init-only properties so Dapper can materialize the row from its columns.</remarks>
public sealed record DelegationRequestLimitChange
{
    /// <summary>The limit before the write; null for no limit.</summary>
    public int? Before { get; init; }

    /// <summary>The limit after the write; null for no limit.</summary>
    public int? After { get; init; }

    /// <summary>Whether the stored value changed.</summary>
    public bool Changed => Before != After;
}
