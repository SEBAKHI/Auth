using Auth.Domain.Enums;

namespace Auth_API.Modules.UserManagement.Contracts;

/// <summary>
/// Request to move an account to the team or to the people who use the applications.
/// </summary>
public record SetAccountTypeRequest(AccountType AccountType);
