using Auth.Application.Common;
using Auth.Domain.Constants;
using Auth.Shared.Http.ErrorContract;

namespace Auth_API.Modules.UserManagement.Contracts;

/// <summary>
/// What giving a role or a permission to several accounts did. The request succeeds even when some
/// accounts were refused: each one is listed with its reason.
/// </summary>
public record BulkAssignmentResponse(int SucceededCount, IReadOnlyList<BulkAssignmentFailureResponse> Failures)
{
    public static BulkAssignmentResponse From(BulkAssignmentResult result, ProblemText text) => new(
        result.SucceededCount,
        result.Failures
            .Select(failure => new BulkAssignmentFailureResponse(
                failure.UserId,
                failure.Error.Code,
                text.Describe(
                    failure.Error.Code,
                    failure.Error.Metadata?.GetValueOrDefault(ErrorMetadataKeys.Args) as object[])))
            .ToList());
}

/// <summary>
/// One refused account: the published error code, and its sentence in the request's language, the
/// two a problem response carries for the same refusal.
/// </summary>
public record BulkAssignmentFailureResponse(Guid UserId, string Code, string? Detail);
