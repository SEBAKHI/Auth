using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using ErrorOr;

namespace Auth_API.Tests.Helpers;

/// <summary>
/// A recording stand-in for the sign-in allowance's ports (OI-326 B1): what a handler marked, what
/// each mark proved, whether the bot check asked its provider, and a required bot check when a test
/// sets one.
/// </summary>
public sealed class SignInAllowanceSpy : ISignInAllowance, ISignInAllowanceBotCheck
{
    /// <summary>How many times the handler marked a success.</summary>
    public int SecretsAccepted => Proofs.Count;

    /// <summary>What each of the handler's marks proved, in order.</summary>
    public List<SignInProof> Proofs { get; } = [];

    /// <summary>The error the bot check's refusal returns; the API never lets it reach a client.</summary>
    public static Error RefusalError => UserErrors.AccountLockedUntil(null);

    /// <inheritdoc />
    public bool RequiresPassedCheck { get; set; }

    /// <summary>How many times the bot-check refusal was asked for.</summary>
    public int OverAllowanceRefusals { get; private set; }

    /// <summary>How many times the bot check said it asked its provider about the request's token.</summary>
    public int ProviderAskedCount { get; private set; }

    /// <inheritdoc />
    public void SecretAccepted(SignInProof proved)
    {
        ArgumentNullException.ThrowIfNull(proved);
        Proofs.Add(proved);
    }

    /// <inheritdoc />
    public void ProviderAsked() => ProviderAskedCount++;

    /// <inheritdoc />
    public Error Refuse()
    {
        OverAllowanceRefusals++;
        return RefusalError;
    }
}
