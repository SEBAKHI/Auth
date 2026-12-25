using System.Text.RegularExpressions;
using Auth_API.Tests.Infrastructure;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// S08 T4: every sign-in exit says what it proved. The builder's
/// <c>authenticationMethods</c> parameter has no default, so the compiler already
/// forces each caller to pass one; this pins WHICH value each passes — the factors
/// that request actually verified — and that none passes Unknown since the
/// authorization-code exchange carries its IdP session's methods (S23). A new caller
/// fails here until it is added with its reason.
/// </summary>
public class BuildAsyncCallerGuardTests
{
    /// <summary>
    /// The callers, and the expression each passes, read from its source. The table
    /// in the PR is this list.
    /// </summary>
    private static readonly Dictionary<string, string> Expected = new()
    {
        // The password was checked.
        ["LoginCommandHandler.cs"] = "AuthenticationMethods.Password",
        // The provider vouched for the person.
        ["ExternalLoginCommandHandler.cs"] = "AuthenticationMethods.ExternalIdentity",
        // An emailed code alone: never a first factor (D2).
        ["VerifyEmailCommandHandler.cs"] = "AuthenticationMethods.EmailCode",
        // Verify-first registration: the emailed code and the password just set, or,
        // with no password set (OI-215), the code as the account's first factor.
        ["CompleteRegistrationCommandHandler.cs"] = "methods",
        // The first factor recorded on the challenge, and the second just settled.
        ["VerifyTwoFactorLoginCommandHandler.cs"] = "methods",
        // The sign-in by emailed code (OI-215): the code, and for an account without a
        // password the first-factor bit (D-215-1).
        ["SignInWithEmailCodeCommandHandler.cs"] = "methods",
        // The entry point's first factor, with the TOTP code when one was claimed.
        ["AccountDeletionRecoverer.cs"] = "methods",
        // The application token exchange: what the IdP session behind the code proved (S23,
        // D-S23-2 (a)), Unknown only for a code issued without one. The session row records
        // it for the application's refreshes; the application token carries none.
        ["ExchangeAuthorizationCodeCommandHandler.cs"] = "methods",
        // S20 PR B: the passkey sign-in: a passkey the device verified the person for
        // (Passkey | PasskeyUserVerified), two factors on its own (M3).
        ["VerifyPasskeyAssertionCommandHandler.cs"] = "methods",
        // OI-318: what the sign-in held for a new password had proved, as its signed ticket says.
        ["SignInWithNewPasswordCommandHandler.cs"] = "ticket.Methods",
    };

    /// <summary>
    /// Every file that names <c>ILoginResponseBuilder</c>, with every
    /// <c>.BuildAsync(</c> call in it — found by the builder's type, so a builder
    /// held under any field or variable name is a caller too.
    /// </summary>
    private static List<(string Name, string Source, List<int> Calls)> Callers() =>
        ApiSourceScan.ProductionSources()
            .Where(file => !file.File.EndsWith("LoginResponseBuilder.cs", StringComparison.Ordinal))
            .Where(file => Regex.IsMatch(file.Source, @"\bILoginResponseBuilder\b"))
            .Select(file => (
                Name: Path.GetFileName(file.File),
                file.Source,
                Calls: Regex.Matches(file.Source, @"\.\s*BuildAsync\s*\(").Select(call => call.Index).ToList()))
            .Where(caller => caller.Calls.Count > 0)
            .ToList();

    /// <summary>The fifth argument of the BuildAsync call that starts at <paramref name="call"/>.</summary>
    private static string MethodsArgument(string source, int call)
    {
        var i = source.IndexOf('(', call) + 1;
        var depth = 0;
        var args = new List<string>();
        var current = new System.Text.StringBuilder();
        for (; i < source.Length; i++)
        {
            var ch = source[i];
            if (ch == '(') depth++;
            if (ch == ')' && depth-- == 0) { args.Add(current.ToString()); break; }
            if (ch == ',' && depth == 0) { args.Add(current.ToString()); current.Clear(); continue; }
            current.Append(ch);
        }

        return Regex.Replace(args[4], @"\s+", string.Empty);
    }

    [Fact]
    public void EverySignInExit_PassesWhatItVerified()
    {
        var callers = Callers();

        callers.Select(c => c.Name).Should().BeEquivalentTo(Expected.Keys,
            "a new sign-in exit must say what it proved, and be listed here with its reason");

        foreach (var (name, source, calls) in callers)
        {
            calls.Should().HaveCount(1, $"{name} signs in through one exit");
            MethodsArgument(source, calls[0]).Should().Be(Regex.Replace(Expected[name], @"\s+", string.Empty), name);
        }
    }

    [Fact]
    public void NoExit_PassesUnknown()
    {
        // Before S23 the application exchange passed Unknown; it now passes what the code's
        // IdP session proved, which its refreshes read (AM5, AM6).
        Callers()
            .Where(c => c.Calls.Any(call =>
                MethodsArgument(c.Source, call).Contains("AuthenticationMethods.Unknown", StringComparison.Ordinal)))
            .Select(c => c.Name)
            .Should().BeEmpty(
                "Unknown asks a platform administrator to sign in again, and an application's refresh under Enforce to end");
    }

    [Fact]
    public void TheMergedExits_BuildTheirMethodsFromWhatTheyVerified()
    {
        var sources = Callers().ToDictionary(c => c.Name, c => c.Source);

        sources["VerifyTwoFactorLoginCommandHandler.cs"].Should().Contain(
            "challenge.PrimaryMethod.With(proof.Value.Methods)");
        sources["AccountDeletionRecoverer.cs"].Should().Contain("var methods = primaryMethod;")
            .And.Contain("methods = methods.With(verified.Value);");
    }

    [Fact]
    public void TheChallengeGates_RecordTheirFirstFactor()
    {
        // The four gates that open a challenge record the factor that opened it,
        // so the verify step can merge it with the second.
        var expected = new Dictionary<string, string>
        {
            ["LoginCommandHandler.cs"] = "AuthenticationMethods.Password",
            ["ExternalLoginCommandHandler.cs"] = "AuthenticationMethods.ExternalIdentity",
            ["VerifyEmailCommandHandler.cs"] = "AuthenticationMethods.EmailCode",
            // OI-215: the code, with the first-factor bit for an account without a password.
            ["SignInWithEmailCodeCommandHandler.cs"] = "methods",
        };

        var gates = ApiSourceScan.ProductionSources()
            .Where(file => file.Source.Contains("_twoFactorChallengeService.CreateChallengeAsync(", StringComparison.Ordinal))
            .ToDictionary(file => Path.GetFileName(file.File), file => file.Source);

        gates.Keys.Should().BeEquivalentTo(expected.Keys);
        foreach (var (name, method) in expected)
        {
            Regex.IsMatch(gates[name], @"CreateChallengeAsync\(\s*user,\s*request\.IpAddress,\s*request\.UserAgent,\s*" + Regex.Escape(method) + @",")
                .Should().BeTrue(name);
        }
    }
}
