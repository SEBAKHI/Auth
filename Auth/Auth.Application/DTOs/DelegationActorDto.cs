namespace Auth.Application.DTOs;

/// <summary>
/// One application in a target application's delegated-access list (OI-293, OAuth token exchange):
/// an actor application, or one the target is still open to.
/// </summary>
public class DelegationActorDto
{
    /// <summary>The actor application's id: the switch's address (<c>…/delegation-actors/{id}</c>).</summary>
    public Guid ApplicationId { get; set; }

    /// <summary>The actor application's code.</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>The actor application's display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Whether the target is open to this application now.</summary>
    public bool IsOpen { get; set; }

    /// <summary>
    /// Whether this application can act now: active, not deleted, holding an active delegation key.
    /// False only for a row the target is still open to, listed so it can be closed.
    /// </summary>
    public bool IsActor { get; set; }

    /// <summary>
    /// The rate limit (OI-309): how many requests the actor's server may send this application for
    /// one person in one minute. Null for a closed row, and for an open one without a limit.
    /// </summary>
    public int? RequestsPerMinutePerPerson { get; set; }
}
