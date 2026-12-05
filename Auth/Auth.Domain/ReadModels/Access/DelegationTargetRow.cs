namespace Auth.Domain.ReadModels.Access;

/// <summary>
/// One application an actor application can act in for one person (OI-293 P5): open to the actor,
/// active, not deleted, demanding no recent sign-in, and admitting that person. The consent page
/// lists these.
/// </summary>
/// <remarks>Init-only properties so Dapper can materialize the row from its columns.</remarks>
public sealed record DelegationTargetRow
{
    /// <summary>The target application's id.</summary>
    public Guid ApplicationId { get; init; }

    /// <summary>The target application's code.</summary>
    public string Code { get; init; } = string.Empty;

    /// <summary>The target application's display name.</summary>
    public string Name { get; init; } = string.Empty;
}
