using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;

namespace Auth_API.Tests.Helpers;

/// <summary>
/// The authorization endpoint's limits for a handler test (OI-326 PR E): a source with room, a person with
/// room, and every code taken, unless a test says otherwise. It records what the handler asked.
/// </summary>
internal sealed class TestAuthorizationRequestLimits : IAuthorizationRequestLimits
{
    /// <summary>The placeholder a refusal returns, as the API's own does: the filter answers it with a 429.</summary>
    public static readonly Error Refused = UserErrors.AccountLockedUntil(null);

    /// <summary>Where a stored request counts, and its ceilings: R1's defaults.</summary>
    public PendingRequestCeiling Ceiling { get; set; } = new("ip:203.0.113.7", null, 1_200, 60_000);

    /// <summary>How many live completed requests one person may hold.</summary>
    public int Completed { get; set; } = 1_200;

    /// <summary>The codes each person may still take; a person not named has room.</summary>
    public Dictionary<Guid, int> CodesLeft { get; } = [];

    /// <summary>The people a code was asked for, in order.</summary>
    public List<Guid> CodesAsked { get; } = [];

    /// <summary>The pending refusals the handler asked to answer, in order.</summary>
    public List<PendingRequestRefusal> PendingRefusals { get; } = [];

    /// <summary>Whether the source is already known full in this instance: refused before the database.</summary>
    public bool KnownFull { get; set; }

    public ErrorOr<PendingRequestCeiling> PendingCeiling(DateTime nowUtc) => KnownFull ? Refused : Ceiling;

    public int CompletedCeiling() => Completed;

    public ErrorOr<Success> TakeCode(Guid userId)
    {
        CodesAsked.Add(userId);
        if (!CodesLeft.TryGetValue(userId, out var left))
        {
            return Result.Success;
        }

        if (left <= 0)
        {
            return Refused;
        }

        CodesLeft[userId] = left - 1;
        return Result.Success;
    }

    public Error RefusePending(PendingRequestCeiling ceiling, PendingRequestRefusal refusal, DateTime nowUtc)
    {
        ceiling.Should().Be(Ceiling, "a refusal names the ceiling it was counted under");
        PendingRefusals.Add(refusal);
        return Refused;
    }
}
