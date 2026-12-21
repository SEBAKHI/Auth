using System.Globalization;
using Auth.Application.Common;
using Auth.Domain.Constants;
using Auth.Shared.Http.ErrorContract;
using Auth_API.Common.Errors;

namespace Auth_API.Modules.UserManagement.Contracts;

/// <summary>
/// What giving a role or a permission to several accounts did. The request succeeds even when some
/// accounts were refused: each one is listed with its reason.
/// </summary>
public record BulkAssignmentResponse(int SucceededCount, IReadOnlyList<BulkAssignmentFailureResponse> Failures)
{
    /// <summary>
    /// Writes each refusal as a problem would: a published code, and its sentence in the request's
    /// culture with <c>Content-Language</c> (ADR 0001, section 2).
    /// </summary>
    public static BulkAssignmentResponse From(BulkAssignmentResult result, ProblemText text, HttpResponse response)
    {
        if (result.Failures.Count > 0)
        {
            response.Headers.ContentLanguage = CultureInfo.CurrentUICulture.Name;
        }

        return new BulkAssignmentResponse(
            result.SucceededCount,
            result.Failures.Select(failure => Describe(failure, text)).ToList());
    }

    private static BulkAssignmentFailureResponse Describe(BulkAssignmentFailure failure, ProblemText text)
    {
        if (ProblemMapping.ErrorOrDefaultCodes.Contains(failure.Error.Code))
        {
            // A programming error, as in ProblemMapping: the exception handler answers 500 and logs it.
            throw new InvalidOperationException(
                $"An error of type {failure.Error.Type} carries the ErrorOr default code {failure.Error.Code}; declare a catalog code.");
        }

        return new BulkAssignmentFailureResponse(
            failure.UserId,
            failure.Error.Code,
            text.Describe(
                failure.Error.Code,
                failure.Error.Metadata?.GetValueOrDefault(ErrorMetadataKeys.Args) as object[]));
    }
}

/// <summary>
/// One refused account: the published error code, and its sentence in the request's language, the
/// two a problem response carries for the same refusal.
/// </summary>
public record BulkAssignmentFailureResponse(Guid UserId, string Code, string? Detail);
