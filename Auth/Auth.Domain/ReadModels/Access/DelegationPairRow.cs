namespace Auth.Domain.ReadModels.Access;

/// <summary>
/// An open delegation pair as the token exchange reads it (OI-309): the target is open to the
/// actor, with the rate limit the issued token carries.
/// </summary>
/// <remarks>Init-only properties so Dapper can materialize the row from its columns.</remarks>
public sealed record DelegationPairRow
{
    /// <summary>
    /// The pair's rate limit: requests per minute the actor's server may send the target for one
    /// person; null for no limit.
    /// </summary>
    public int? RequestsPerMinutePerPerson { get; init; }
}
