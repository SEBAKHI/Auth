using Auth.Application.Features.Users.CreateUsers;
using Auth.Domain.Enums;

namespace Auth_API.Modules.UserManagement.Contracts;

/// <summary>
/// The people a batch adds. <see cref="RequirePasswordChange"/> is the manual entry's, on when left out;
/// the welcome message has no password to change.
/// </summary>
public record BulkCreateUsersRequest(
    IReadOnlyList<NewAccountRequest>? People,
    bool? RequirePasswordChange = null)
{
    /// <summary>
    /// The people as the command takes them. Without passwords for the welcome message: one sent
    /// there is dropped, never stored.
    /// </summary>
    public IReadOnlyList<NewAccount> ToAccounts(bool withPasswords = true) =>
        (People ?? []).Select(person => new NewAccount(
            person?.Email ?? string.Empty,
            person?.FirstName,
            person?.LastName,
            withPasswords ? person?.Password : null,
            person?.PhoneNumber,
            person?.PreferredLanguage,
            person?.TimeZone,
            person?.AccountType ?? AccountType.Team,
            person?.RoleId)).ToList();
}

/// <summary>One person of a batch; <see cref="RoleId"/> is given after the account exists.</summary>
public record NewAccountRequest(
    string? Email,
    string? FirstName = null,
    string? LastName = null,
    string? Password = null,
    string? PhoneNumber = null,
    string? PreferredLanguage = null,
    string? TimeZone = null,
    AccountType? AccountType = null,
    Guid? RoleId = null)
{
    /// <summary>The generated text of a record prints every member: this one leaves the password out.</summary>
    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Email = {Email}, AccountType = {AccountType}, RoleId = {RoleId}");
        return true;
    }
}

/// <summary>The addresses to check before a batch is saved.</summary>
public record CheckNewAddressesRequest(IReadOnlyList<string>? Emails);
