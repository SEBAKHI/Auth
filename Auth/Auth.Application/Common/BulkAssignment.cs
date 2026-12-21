using Auth.Application.Validators.Rules;
using ErrorOr;

namespace Auth.Application.Common;

/// <summary>
/// What a request that gives one role or permission to several accounts did: how many it reached,
/// and each account it was refused for with the reason.
/// </summary>
public sealed record BulkAssignmentResult(int SucceededCount, IReadOnlyList<BulkAssignmentFailure> Failures);

/// <summary>One account the assignment was refused for.</summary>
public sealed record BulkAssignmentFailure(Guid UserId, Error Error);

/// <summary>
/// Runs a single-account command once per account and collects the refusals.
/// </summary>
/// <remarks>
/// Every account goes through the command an administrator uses for one person, so the checks (no
/// amplification, the second-factor rule, access to the application) and the audit entry are that
/// command's, never a copy that could drift from it. One refusal does not undo the others. An
/// exception still ends the request: the accounts already done keep the assignment, and a client
/// that asks again is offered only the rest.
/// <para>
/// One at a time on purpose: the accounts share one database scope, and
/// <see cref="SharedValidationRules.MaxBulkAccounts"/> bounds the loop.
/// </para>
/// </remarks>
public static class BulkAssignment
{
    /// <param name="userIds">The accounts, each asked once.</param>
    /// <param name="assign">
    /// Sends the one-account command. It is given no way to be cancelled: the command writes the
    /// assignment and then its audit entry, and a caller that goes away between the two would leave
    /// authority nobody recorded.
    /// </param>
    /// <param name="cancellationToken">The request's, honoured between two accounts.</param>
    public static async Task<BulkAssignmentResult> RunAsync<T>(
        IEnumerable<Guid> userIds,
        Func<Guid, Task<ErrorOr<T>>> assign,
        CancellationToken cancellationToken)
    {
        var succeeded = 0;
        var failures = new List<BulkAssignmentFailure>();

        foreach (var userId in userIds.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();

            var result = await assign(userId);
            if (result.IsError)
            {
                failures.Add(new BulkAssignmentFailure(userId, result.FirstError));
            }
            else
            {
                succeeded++;
            }
        }

        return new BulkAssignmentResult(succeeded, failures);
    }
}
