using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using ErrorOr;

namespace Auth_API.Tests.Helpers;

/// <summary>
/// A recording stand-in for the sign-in allowance's ports (OI-326 B1): what a handler marked, which
/// accounts its marks named, and a required bot check when a test sets one.
/// </summary>
public sealed class SignInAllowanceSpy : ISignInAllowance, ISignInAllowanceBotCheck
{
    /// <summary>How many times the handler marked a success.</summary>
    public int SecretsAccepted { get; private set; }

    /// <summary>The accounts the handler's marks named, in order; a mark that names none adds nothing.</summary>
    public List<Guid> AccountsNamed { get; } = [];

    /// <summary>The error the bot check's refusal returns; the API never lets it reach a client.</summary>
    public static Error RefusalError => UserErrors.AccountLockedUntil(null);

    /// <inheritdoc />
    public bool RequiresPassedCheck { get; set; }

    /// <summary>How many times the bot-check refusal was asked for.</summary>
    public int OverAllowanceRefusals { get; private set; }

    /// <inheritdoc />
    public void SecretAccepted(Guid? provedAccount)
    {
        SecretsAccepted++;
        if (provedAccount is { } account)
        {
            AccountsNamed.Add(account);
        }
    }

    /// <inheritdoc />
    public Error Refuse()
    {
        OverAllowanceRefusals++;
        return RefusalError;
    }
}
