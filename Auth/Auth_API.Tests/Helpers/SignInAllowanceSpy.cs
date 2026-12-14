using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using ErrorOr;

namespace Auth_API.Tests.Helpers;

/// <summary>
/// A recording stand-in for the sign-in allowance's ports (OI-326 B1): what a handler marked, which
/// accounts it named, and a full window or a required bot check when a test sets one. It refuses
/// nothing unless told to.
/// </summary>
public sealed class SignInAllowanceSpy : ISignInAllowance, ISignInAllowanceBotCheck
{
    /// <summary>How many times the handler marked a success.</summary>
    public int SecretsAccepted { get; private set; }

    /// <summary>The accounts the handler named, in order.</summary>
    public List<Guid> AccountsAsked { get; } = [];

    /// <summary>The accounts whose window a test filled.</summary>
    public HashSet<Guid> FullAccounts { get; } = [];

    /// <summary>The error a refusal returns; the API never lets it reach a client.</summary>
    public static Error RefusalError => UserErrors.AccountLockedUntil(null);

    /// <inheritdoc />
    public bool RequiresPassedCheck { get; set; }

    /// <summary>How many times the bot-check refusal was asked for.</summary>
    public int OverAllowanceRefusals { get; private set; }

    /// <inheritdoc />
    public void SecretAccepted() => SecretsAccepted++;

    /// <inheritdoc />
    public Error? AccountRefusal(Guid accountId)
    {
        AccountsAsked.Add(accountId);
        return FullAccounts.Contains(accountId) ? RefusalError : null;
    }

    /// <inheritdoc />
    public Error Refuse()
    {
        OverAllowanceRefusals++;
        return RefusalError;
    }
}
