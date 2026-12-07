namespace Auth.Domain.ReadModels.Access;

/// <summary>
/// One application that may be shown in a target application's delegated-access list (OI-293):
/// an actor application, or an application the target is still open to.
/// </summary>
/// <remarks>
/// An actor application is active, not deleted, and holds at least one unrevoked key of purpose
/// <see cref="Enums.MachineKeyPurpose.Delegation"/>. A row the target is open to whose
/// application is no longer one (its key revoked, the application switched off or deleted) is
/// still listed, with <see cref="IsActor"/> false, so the target can close it.
/// Init-only properties so Dapper can materialize the row from its columns.
/// </remarks>
public sealed record DelegationActorRow
{
    /// <summary>The actor application's id.</summary>
    public Guid ApplicationId { get; init; }

    /// <summary>The actor application's code (its <c>client_id</c>).</summary>
    public string Code { get; init; } = string.Empty;

    /// <summary>The actor application's display name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Whether the target is open to this application now.</summary>
    public bool IsOpen { get; init; }

    /// <summary>Whether this application is an actor application now (see the remarks).</summary>
    public bool IsActor { get; init; }

    /// <summary>
    /// The pair's rate limit (OI-309): requests per minute the actor's server may send the target
    /// for one person. Null for a closed pair, and for an open one without a limit.
    /// </summary>
    public int? RequestsPerMinutePerPerson { get; init; }
}
