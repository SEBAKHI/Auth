using Auth.Application.Features.Users.Common;
using Auth.Domain.Enums;
using ErrorOr;

namespace Auth.Application.Features.Users.CreateUsers;

/// <summary>
/// One person of a batch. <see cref="Password"/> is there in the manual entry and never in the welcome
/// message; <see cref="RoleId"/> is the role the batch gives, or the one chosen for this person.
/// </summary>
public sealed record NewAccount(
    string Email,
    string? FirstName,
    string? LastName,
    string? Password,
    string? PhoneNumber,
    string? PreferredLanguage,
    string? TimeZone,
    AccountType AccountType,
    Guid? RoleId) : INewAccountFields
{
    /// <summary>The generated text of a record prints every member: this one leaves the password out.</summary>
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Email = {Email}, AccountType = {AccountType}, RoleId = {RoleId}");
        return true;
    }
}

/// <summary>
/// What a batch did: the people added, each with the refusal of its role if there was one, and the
/// people refused, each with its reason. Every one is named by its place in the request.
/// </summary>
public sealed record BulkCreationResult(
    IReadOnlyList<CreatedAccount> Created,
    IReadOnlyList<RefusedAccount> Refused);

/// <summary>An account the batch added. <see cref="RoleError"/>: the account exists, its role was refused.</summary>
public sealed record CreatedAccount(int Index, Guid UserId, Error? RoleError);

/// <summary>A person the batch did not add, and why. Nothing of them was written.</summary>
public sealed record RefusedAccount(int Index, Error Error);
