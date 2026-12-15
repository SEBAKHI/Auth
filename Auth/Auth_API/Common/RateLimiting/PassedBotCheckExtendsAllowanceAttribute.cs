namespace Auth_API.Common.RateLimiting;

/// <summary>
/// Marks a sign-in surface of the <c>login</c> policy whose command carries the bot check (S13):
/// above its network's failure allowance, and up to twice it, an attempt there still goes on when
/// the check passes it (OI-326, owner decision Q3 (b)). Every other surface of the policy is
/// refused at the allowance until the window ends.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class PassedBotCheckExtendsAllowanceAttribute : Attribute;
