namespace Auth_API.Modules.UserManagement.Contracts;

/// <summary>
/// Request to create a user. <c>RequirePasswordChange</c> asks the new owner to
/// replace the administrator's password at the first sign-in; omitted, it is false,
/// which is how every caller behaved before it existed.
/// </summary>
public record CreateUserRequest(
    string Email,
    string Password,
    string FirstName,
    string LastName,
    string? PhoneNumber = null,
    string? PreferredLanguage = null,
    string? TimeZone = null,
    string? Theme = null,
    bool RequirePasswordChange = false);
