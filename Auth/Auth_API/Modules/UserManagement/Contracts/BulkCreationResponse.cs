using System.Globalization;
using Auth.Application.Features.Users.CreateUsers;
using Auth.Domain.Constants;
using Auth.Shared.Http.ErrorContract;
using Auth_API.Common.Errors;
using ErrorOr;

namespace Auth_API.Modules.UserManagement.Contracts;

/// <summary>
/// What a batch did. The request succeeds even when some people were refused: each is named by its place
/// in the request, with the reason; and an account added whose role was refused carries that reason.
/// </summary>
public record BulkCreationResponse(
    IReadOnlyList<CreatedAccountResponse> Created,
    IReadOnlyList<RefusedAccountResponse> Refused)
{
    /// <summary>Each reason as a problem would carry it: a published code, and its sentence in the request's culture.</summary>
    public static BulkCreationResponse From(BulkCreationResult result, ProblemText text, HttpResponse response)
    {
        if (result.Refused.Count > 0 || result.Created.Any(account => account.RoleError is not null))
        {
            response.Headers.ContentLanguage = CultureInfo.CurrentUICulture.Name;
        }

        return new BulkCreationResponse(
            result.Created
                .Select(account => new CreatedAccountResponse(
                    account.Index, account.UserId, account.RoleError is { } error ? Describe(error, text) : null))
                .ToList(),
            result.Refused.Select(person => new RefusedAccountResponse(person.Index, Describe(person.Error, text))).ToList());
    }

    private static BulkCreationReason Describe(Error error, ProblemText text)
    {
        if (ProblemMapping.ErrorOrDefaultCodes.Contains(error.Code))
        {
            // A programming error, as in ProblemMapping: the exception handler answers 500 and logs it.
            throw new InvalidOperationException(
                $"An error of type {error.Type} carries the ErrorOr default code {error.Code}; declare a catalog code.");
        }

        return new BulkCreationReason(
            error.Code,
            text.Describe(error.Code, error.Metadata?.GetValueOrDefault(ErrorMetadataKeys.Args) as object[]));
    }
}

/// <summary>An account added: its place in the request, its id, and why its role was refused, if it was.</summary>
public record CreatedAccountResponse(int Index, Guid UserId, BulkCreationReason? RoleError);

/// <summary>A person not added, and why.</summary>
public record RefusedAccountResponse(int Index, BulkCreationReason Error);

/// <summary>The published code, and its sentence in the request's language.</summary>
public record BulkCreationReason(string Code, string? Detail);
