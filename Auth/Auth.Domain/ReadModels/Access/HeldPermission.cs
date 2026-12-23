using Auth.Domain.Errors;
using Auth.Domain.ValueObjects;
using ErrorOr;

namespace Auth.Domain.ReadModels.Access;

/// <summary>
/// One way an account holds a permission right now: the code as stored, and when that way ends
/// (UTC; null when it does not). A code held in two ways comes twice when they end differently.
/// </summary>
public sealed record HeldPermission(string Code, DateTime? EndsAt)
{
    /// <summary>
    /// Whether the holder of <paramref name="held"/> may give <paramref name="requestedCodes"/>
    /// until <paramref name="grantEndsAt"/> (UTC; null: with no end). Nobody gives what they do not
    /// hold, nor for longer than they hold it. The same moment is allowed.
    /// </summary>
    /// <remarks>
    /// Each code reaches as far as the farthest of what covers it, by the matching every permission
    /// check uses (<see cref="PermissionCode.Matches"/>), so a second way with no end lifts the
    /// limit; the codes together reach only as far as the nearest of them.
    /// </remarks>
    public static ErrorOr<Success> EnsureMayGrant(
        IEnumerable<HeldPermission> held,
        IEnumerable<string> requestedCodes,
        DateTime? grantEndsAt)
    {
        var holdings = held.Select(one => (Code: PermissionCode.From(one.Code), one.EndsAt)).ToList();

        DateTime? limit = null;
        foreach (var code in requestedCodes)
        {
            var ends = holdings.Where(one => one.Code.Matches(code)).Select(one => one.EndsAt).ToList();
            if (ends.Count == 0)
            {
                return PermissionErrors.CannotGrantHigherPermission;
            }

            var farthest = ends.Contains(null) ? null : ends.Max();
            if (limit is null || farthest < limit)
            {
                limit = farthest;
            }
        }

        return limit is not { } end || grantEndsAt <= end
            ? Result.Success
            : PermissionErrors.CannotGrantBeyondOwnEnd(end);
    }
}
