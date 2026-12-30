using System.Text.RegularExpressions;
using Match = System.Text.RegularExpressions.Match;
using Auth_API.Tests.Infrastructure;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// X12, review 64 F5: who may call the statements that count a wrong password,
/// lift a lock or start a new count. Owner decision G8 names the exits (a sign-in
/// that proved the password, a completed reset, a change-password, an
/// administrator), and <c>BuildAsyncCallersRepairGuardTests</c> pins the builder's
/// callers; this pins the rest, read from the production source, so a provider,
/// emailed-code or token path that starts calling one of them fails here first.
/// Beside them (S14), every call that checks a secret against its Argon2id hash,
/// and (OI-346) every call that compares a mailed code, each with what bounds the
/// guesses there.
/// </summary>
/// <remarks>
/// <para>
/// Each call <c>receiver.Method(</c> is attributed to the type its receiver is
/// declared with in the same file (a field, parameter or local), and a receiver of
/// unknown type fails the test rather than slipping through. The names are the
/// methods as they are today: rename the list, not the code.
/// </para>
/// <para>
/// Deliberate break: add <c>await _accountLockout.ClearAutomaticLockAsync(user.Id,
/// cancellationToken);</c> to ExternalLoginCommandHandler's familiar branch.
/// </para>
/// </remarks>
public class LockStatementCallersSourceGuardTests
{
    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        // The lockout's own writes: one class each owns the decision to call them.
        // The door a password goes through: the password sign-in, a signed-in person proving
        // themself again, and a change of password.
        ["IAccountLockout.RecordPasswordFailureAsync"] = ["PasswordDoor.cs"],
        ["IAccountLockout.RecordSignInAsync"] = ["LoginResponseBuilder.cs"],
        ["IAccountLockout.ClearAutomaticLockAsync"] = ["ResetPasswordCommandHandler.cs", "PasswordChange.cs"],
        // OI-215: the sign-in by emailed code repairs a lapsed lock as the provider
        // sign-in does, and lifts none.
        ["IAccountLockout.RepairLapsedLockAsync"] =
            ["PasswordDoor.cs", "ExternalLoginCommandHandler.cs", "VerifyEmailCommandHandler.cs",
             "SignInWithEmailCodeCommandHandler.cs"],

        // The repository's statements: only through the lockout, which applies the
        // normalized limits and writes the signals.
        ["IUserRepository.RecordSuccessfulLoginAsync"] = ["AccountLockout.cs"],
        ["IUserRepository.ClearAutomaticLockAsync"] = ["AccountLockout.cs"],
        ["IUserRepository.RepairLapsedLockAsync"] = ["AccountLockout.cs"],
        ["IUserRepository.RecordFailedLoginAsync"] = ["AccountLockout.cs"],

        // An administrator's status action. The two that can leave the platform
        // without a full administrator write through the locked change (OI-224).
        ["IUserRepository.SetAccountStatusAsync"] =
        [
            "UnlockAccountCommandHandler.cs", "ActivateAccountCommandHandler.cs",
        ],
        ["IAccountAuthorityChange.SetAccountStatusAsync"] =
        [
            "LockAccountCommandHandler.cs", "DeactivateAccountCommandHandler.cs",
        ],
    };

    /// <summary>
    /// Every call of <c>IPasswordHasher.VerifyPassword</c>, by its file (a file with two calls stands
    /// twice), with what bounds the guesses there. A new call fails the test until somebody says what
    /// bounds it, here.
    /// </summary>
    private static readonly (string File, string Bound)[] SecretChecks =
    [
        ("PasswordDoor.cs", "a wrong password counts on the account, which locks"),
        ("LoginCommandHandler.cs",
            "an account waiting for its deletion, which never locks: the ceiling of the network it is asked from is checked before "
            + "the hash and after it, and each wrong password is recorded (ConsecutiveFailureMode Enforce, the default)"),
        ("RecoverAccountCommandHandler.cs", "the same account, under the same ceiling and records"),
        ("PasswordChange.cs", "the new password against the earlier ones: past the door, or behind the ticket of a sign-in already made, so nothing is guessed"),
        ("PasswordChange.cs", "the new password against the present one: behind the same"),
        ("ResetPasswordCommandHandler.cs", "the new password against the earlier ones: behind the link's own token, so nothing is guessed"),
        ("ResetPasswordCommandHandler.cs", "the new password against the present one: behind the link's token as well"),
        ("ValidateApiKeyQueryHandler.cs", "only a key of the calling application itself, under apikey-validate; its secret is 32 random characters"),
        ("TotpService.cs", "a recovery code: the attempt is reserved on the account before any code is checked"),
        ("SeededAdministratorPassword.cs", "the setup tool, on its own input"),
    ];

    /// <summary>
    /// Every call of <c>IOtpHasher.Verify</c>, and of the comparison that several share, by its file (a file with two
    /// calls stands twice), with what bounds the guesses there. A new call fails the test until somebody says what
    /// bounds it, here.
    /// </summary>
    private static readonly (string File, string Bound)[] CodeChecks =
    [
        ("PendingRegistrationRepository.cs",
            "sign-up, sign-in by code and recovery by code: the wrong codes of the address in 24 hours, then the five of the code, both judged first"),
        ("PendingRegistrationRepository.cs", "the same code again where its row is spent, in a request that passed the check above: a mismatch is a replaced row, not a guess"),
        ("UserRepository.cs", "the same code again where its row becomes an account: behind the same check"),
        ("VerifyEmailCommandHandler.cs", "confirming an address: the wrong codes of the account in 24 hours and the five of the code, reserved first"),
        ("DeletionOtpService.cs",
            "deleting an account: the same two, reserved first; the public page stops at the day's number and the app at twice it, over one count"),
        ("EmailCodeProofStrategy.cs", "every emailed code of a second step: the attempt is reserved on its challenge first"),
        ("EmailCodeProofStrategy.cs", "the codes a newer one replaced, to name the answer: none of them is accepted, so nothing is guessed"),
        ("ConfirmEmailCodeCommandHandler.cs", "the same comparison, to switch the emailed code on: reserved on its challenge first"),
        ("ReauthenticateCommandHandler.cs", "the same comparison, an account without a password proving itself again: reserved on its challenge first"),
        ("FirstFactorEmailProof.cs", "a first authenticator app or passkey: somebody signed in, five attempts on each code, reserved first"),
        ("TransferOwnershipCommandHandler.cs", "an organization's owner, signed in: five attempts on each code, reserved first"),
        ("SecretOperationChallengeService.cs", "an administrator, signed in: five attempts on each code, claimed first"),
    ];

    private static readonly string[] Methods =
        Allowed.Keys.Select(key => key[(key.IndexOf('.') + 1)..]).Distinct().ToArray();

    private static readonly Regex Call = new(
        $@"\b(?<receiver>\w+)\s*\.\s*(?<method>{string.Join('|', Methods)})\s*\(");

    /// <summary>Every call of a pinned method, as (type.method, file); an unknown receiver type reads "?".</summary>
    internal static List<(string Statement, string File)> Calls(string fileName, string source)
    {
        var calls = new List<(string, string)>();
        foreach (Match call in Call.Matches(source))
        {
            var receiver = call.Groups["receiver"].Value;
            var declared = Regex.Match(
                source, $@"\b(IAccountLockout|AccountLockout|IUserRepository|UserRepository|IAccountAuthorityChange)\??\s+{Regex.Escape(receiver)}\b");
            var type = declared.Success ? "I" + declared.Groups[1].Value.TrimStart('I') : "?";
            calls.Add(($"{type}.{call.Groups["method"].Value}", fileName));
        }

        return calls;
    }

    private static List<(string Statement, string File)> ProductionCalls() =>
        ApiSourceScan.ProductionSources()
            .SelectMany(file => Calls(Path.GetFileName(file.File), file.Source))
            .ToList();

    [Fact]
    public void EveryCallOfALockStatement_ComesFromAnAllowedCaller()
    {
        var calls = ProductionCalls();

        calls.Should().NotBeEmpty();
        foreach (var (statement, file) in calls)
        {
            Allowed.Should().ContainKey(statement, $"{file} calls {statement}, a receiver this guard cannot place");
            Allowed[statement].Should().Contain(file, $"{file} may not call {statement} (owner decision G8 names the exits)");
        }
    }

    [Fact]
    public void EveryAllowedCaller_StillCallsIt()
    {
        // A list that no longer matches the code pins nothing.
        var calls = ProductionCalls().ToHashSet();

        foreach (var (statement, files) in Allowed)
        {
            foreach (var file in files)
            {
                calls.Should().Contain((statement, file), $"{file} is listed as calling {statement}");
            }
        }
    }

    [Fact]
    public void EveryCheckAgainstAnArgon2idHash_IsNamed_WithWhatBoundsItsGuesses()
    {
        ApiSourceScan.ProductionSources()
            .SelectMany(file => Regex.Matches(file.Source, @"\.\s*VerifyPassword\s*\(").Select(_ => Path.GetFileName(file.File)))
            .Should().BeEquivalentTo(
                SecretChecks.Select(check => check.File),
                "a new check of a secret is named in SecretChecks, with what bounds the guesses there");
    }

    /// <summary>
    /// The files that compare a mailed code: every use of a method named <c>Verify</c>, or of the comparison that several
    /// share (<c>EmailCodeProofStrategy.IsLiveCode</c>), called or handed on, unless its receiver is declared in the
    /// same file as the hasher of the long random credentials, whose method has the same name. A receiver of any other
    /// type, or of an unknown one, is on the list.
    /// </summary>
    internal static List<string> CodeComparisons(string fileName, string source) =>
        Regex.Matches(source, @"\.\s*(?:Verify|IsLiveCode)\s*(?=[(),;])")
            .Select(use => Regex.Match(source[Math.Max(0, use.Index - 200)..use.Index], @"(\w+)\W*$").Groups[1].Value)
            .Where(receiver => receiver.Length == 0
                || !Regex.IsMatch(source, $@"\bICredentialHasher\??\s+{Regex.Escape(receiver)}\b"))
            .Select(_ => fileName)
            .ToList();

    [Fact]
    public void EveryComparisonOfAMailedCode_IsNamed_WithWhatBoundsItsGuesses()
    {
        ApiSourceScan.ProductionSources()
            .SelectMany(file => CodeComparisons(Path.GetFileName(file.File), file.Source))
            .Should().HaveCountGreaterThanOrEqualTo(5, "a scan that reaches nothing pins nothing")
            .And.BeEquivalentTo(
                CodeChecks.Select(check => check.File),
                "a new comparison of a mailed code is named in CodeChecks, with what bounds the guesses there");
    }

    [Theory]
    [InlineData("private readonly IOtpHasher _otpHasher; bool M() => _otpHasher.Verify(scope, code, hash);", 1)]
    [InlineData("bool M(IOtpHasher codes) => codes . Verify (scope, code, hash) && codes?.Verify(scope, code, hash);", 2)]
    [InlineData("bool M(HmacOtpHasher hasher) => hasher.Verify(scope, code, hash);", 1)]
    [InlineData("bool M() => Hashers().Verify(scope, code, hash);", 1)]
    [InlineData("bool M() => hashes.Any(unknown!.Verify);", 1)]
    [InlineData("bool M() => EmailCodeProofStrategy.IsLiveCode(hasher, challenge, code);", 1)]
    [InlineData("private readonly ICredentialHasher _tokens; bool M() => _tokens.Verify(purpose, token, hash);", 0)]
    [InlineData("var text = \"The write failed. Verify the path.\";", 0)]
    [InlineData("bool M(ICredentialHasher tokens, IOtpHasher codes) => tokens.Verify(p, t, h) || codes.Verify(s, c, h);", 1)]
    public void CodeComparisons_ReachesEachShape(string source, int expected)
    {
        CodeComparisons("Example.cs", source).Should().HaveCount(expected);
    }

    [Theory]
    [InlineData("private readonly IAccountLockout _lock; void M() { _lock.ClearAutomaticLockAsync(id, ct); }", "IAccountLockout.ClearAutomaticLockAsync")]
    [InlineData("private readonly IUserRepository _users; void M() { _users . ClearAutomaticLockAsync (id, ct); }", "IUserRepository.ClearAutomaticLockAsync")]
    [InlineData("void M(IUserRepository repo) => repo.SetAccountStatusAsync(id, change, actor, ct);", "IUserRepository.SetAccountStatusAsync")]
    [InlineData("void M() { other.RepairLapsedLockAsync(id, ct); }", "?.RepairLapsedLockAsync")]
    public void Calls_AttributesEachShapeToItsReceiversType(string source, string expected)
    {
        Calls("Example.cs", source).Should().Equal([(expected, "Example.cs")]);
    }
}
