using Auth.Domain.Enums;
using Auth.Infrastructure.Persistence;

namespace Auth_API.Tests.Helpers;

/// <summary>What <see cref="AccountLook"/> reads of the account, for a <see cref="RecordingDbConnectionFactory"/>.</summary>
internal static class AccountLookDoubles
{
    /// <summary>The account's row for the look, and null (no row) for every other command.</summary>
    public static object? Row(
        RecordedCommand command,
        DateTime? passwordChangedAt = null,
        UserStatus status = UserStatus.Active,
        int failedAttempts = 0,
        DateTime? lockoutEndUtc = null) =>
        command.CommandText == AccountLook.Sql
            ? new
            {
                Status = (int)status,
                FailedAttempts = failedAttempts,
                LockoutEndUtc = lockoutEndUtc,
                PasswordChangedAt = passwordChangedAt
            }
            : null;
}
