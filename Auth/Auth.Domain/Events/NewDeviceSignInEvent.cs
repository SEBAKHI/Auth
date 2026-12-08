using Auth.Domain.Primitives;

namespace Auth.Domain.Events;

/// <summary>
/// Raised when a sign-in succeeds from a device this user has not been seen on
/// before — and not on their very first sign-in, which would be reporting the
/// action they are performing back to them.
/// </summary>
/// <param name="DeviceName">Human label such as "Chrome on Windows", or null when unrecognised.</param>
/// <param name="IpAddress">The address the sign-in came from, or null when unavailable.</param>
/// <param name="SignedInAtUtc">When it happened.</param>
public record NewDeviceSignInEvent(
    Guid UserId,
    string Email,
    string DisplayName,
    string? DeviceName,
    string? IpAddress,
    DateTime SignedInAtUtc) : IDomainEvent
{
    /// <summary>
    /// What <c>ToString()</c> prints: the account id only. The record carries the email
    /// address and the client address, which no log line may hold (S25, AD11), even through
    /// an event written whole by mistake.
    /// </summary>
    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("UserId = ").Append(UserId);
        return true;
    }
}
