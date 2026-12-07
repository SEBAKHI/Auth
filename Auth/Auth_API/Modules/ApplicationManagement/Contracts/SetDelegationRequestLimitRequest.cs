using System.Text.Json.Serialization;

namespace Auth_API.Modules.ApplicationManagement.Contracts;

/// <summary>
/// Body of <c>PUT api/v1/applications/{applicationId}/delegation-actors/{actorId}/request-limit</c>
/// (OI-309).
/// </summary>
/// <remarks>
/// A body that does not name the limit is refused, never read as "no limit": the JSON reader sets
/// <see cref="RequestsPerMinutePerPerson"/> only for a member that is present, <c>null</c> included,
/// and the command's validator refuses a limit that was not stated, with its catalog code (ADR 0001:
/// requiredness is a validator rule, never a <c>required</c> member).
/// </remarks>
public sealed class SetDelegationRequestLimitRequest
{
    private readonly int? _requestsPerMinutePerPerson;

    /// <summary>
    /// How many requests the acting application's server may send this application for one person
    /// in one minute, from 1 to 100,000; <c>null</c> removes the limit.
    /// </summary>
    public int? RequestsPerMinutePerPerson
    {
        get => _requestsPerMinutePerPerson;
        init
        {
            _requestsPerMinutePerPerson = value;
            IsRequestsPerMinutePerPersonStated = true;
        }
    }

    /// <summary>Whether the body named the limit at all, <c>null</c> included. Not on the wire.</summary>
    [JsonIgnore]
    public bool IsRequestsPerMinutePerPersonStated { get; private set; }
}
