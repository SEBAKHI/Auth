using System.Text.RegularExpressions;
using Auth.Application.Interfaces;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Tests.Infrastructure;

namespace Auth_API.Tests.Authorization;

/// <summary>
/// S08 T11: withholding platform authority from a token is only as good as the
/// places that read platform authority somewhere else. Every live reader of a
/// user's platform permissions is listed here with why it cannot hand back what
/// the token was minted without; a new one fails this guard until it is.
/// </summary>
/// <remarks>
/// Two ways a live reader is safe: it sits behind a platform <c>[RequirePermission]</c>
/// code, which the withheld token cannot satisfy (the route-aware organization
/// fallback applies to <c>org:</c> codes only); or it takes the token's word as well
/// (<c>platformAuthorityInToken</c>, the credential-stats claims) — claim AND live grant.
/// </remarks>
public class LivePlatformAuthorityGuardTests
{
    private static readonly List<(string Name, string Source)> Sources = ApiSourceScan.ProductionSources()
        // Line endings normalized: a Windows checkout has CRLF, the repository LF.
        .Select(file => (Path.GetFileName(file.File), file.Source.Replace("\r\n", "\n")))
        .ToList();

    private static string Source(string name) => Sources.Single(s => s.Name == name).Source;

    [Fact]
    public void TheOnlyPermissionCheckerConsumer_IsCredentialStats_AndItAsksTheTokenFirst()
    {
        var consumers = Sources
            .Where(s => s.Name is not ("IPermissionChecker.cs" or "PermissionChecker.cs" or "Program.cs"))
            .Where(s => Regex.IsMatch(s.Source, @"\bIPermissionChecker\b"))
            .Select(s => s.Name);

        consumers.Should().BeEquivalentTo(["GetCredentialStatsQueryHandler.cs"],
            "a new live permission check must take the token's word too, or a withheld session reads around it");

        var handler = Source("GetCredentialStatsQueryHandler.cs");
        handler.Should().Contain("request.TokenGrantsApiKeysRead\n            && await _permissionChecker.HasPermissionAsync(")
            .And.Contain("request.TokenGrantsWebhookKeysRead\n            && await _permissionChecker.HasPermissionAsync(");

        var controller = Source("DashboardController.cs");
        controller.Should().Contain("TokenGrantsApiKeysRead = HasPermissionClaim(PermissionCodes.ApiKeys.Read)")
            .And.Contain("TokenGrantsWebhookKeysRead = HasPermissionClaim(PermissionCodes.WebhookKeys.Read)");
    }

    /// <summary>
    /// Callers of the platform form of <c>GetUserEffectivePermissionsAsync(userId, ct)</c> in
    /// Application, each with why it is safe.
    /// </summary>
    /// <summary>
    /// Every method that reads a user's roles or permissions live, by the interface
    /// that offers it. A call is found by its receiver's TYPE — an identifier
    /// declared as one of these interfaces, then any of these methods called on it —
    /// so neither a field's name nor an argument's name lets a new reader through.
    /// </summary>
    private static readonly Dictionary<Type, string[]> GrantReads = new()
    {
        [typeof(IPermissionRepository)] =
        [
            "GetUserEffectivePermissionsAsync", "GetUserEffectiveGrantsAsync", "UserHasPermissionAsync",
            "GetUsersHoldingPlatformPermissionsAsync", "GetUsersEffectivePermissionsAsync", "GetUsersHoldingWildcardPermissionAsync",
        ],
        [typeof(IPermissionChecker)] = ["HasPermissionAsync", "HasAnyPermissionAsync", "HasAllPermissionsAsync", "GetUserPermissionsAsync"],
        [typeof(IRoleRepository)] = ["GetUserRolesAsync", "GetUserRolesForApplicationAsync", "GetUserRolesForUsersAsync"],
        [typeof(IUserRepository)] = ["GetUserRolesAsync", "GetUserRoleAsync", "GetUserPermissionsAsync", "GetUserPermissionAsync"],
    };

    /// <summary>The interfaces and their implementations: where the reads are defined, not used.</summary>
    private static readonly string[] GrantReadDefinitions =
    [
        "IPermissionRepository.cs", "PermissionRepository.cs", "IPermissionChecker.cs", "PermissionChecker.cs",
        "IRoleRepository.cs", "RoleRepository.cs", "IUserRepository.cs", "UserRepository.cs",
    ];

    private static readonly Dictionary<string, string> PlatformReaders = new()
    {
        ["TokenClaimsResolver.cs"] = "the mint itself: what the policy then decides on",
        ["PermissionGrantGuard.cs"] = "every caller sits behind a platform [RequirePermission] code (pinned below)",
        ["OrganizationGrantGuard.cs"] = "reachable on org_perm alone, so it takes platformAuthorityInToken (pinned below)",
        ["GetCredentialStatsQueryHandler.cs"] = "asks the token first (pinned above)",
        ["ExternalLoginCommandHandler.cs"] = "the subject's own grants, for a warning on its own link event; authorizes nothing",
        ["CreateUserCommandHandler.cs"] = "the created user's grants, for the response; authorizes nothing",
        ["GetUserByIdQueryHandler.cs"] = "the target user's grants, for display; authorizes nothing",
        ["GetUsersQueryHandler.cs"] = "the listed users' grants, for display; authorizes nothing",
        ["UpdateUserCommandHandler.cs"] = "the updated user's grants, for the response; authorizes nothing",
        ["UpdateProfileCommandHandler.cs"] = "the person's own grants, for the type their own save answers with, as the read of their profile does; authorizes nothing",
        ["GetUserRolesQueryHandler.cs"] = "the target user's roles, for display; authorizes nothing",
        ["GetUserPermissionsQueryHandler.cs"] = "the target user's direct permissions, for display; authorizes nothing",
        ["AssignRoleCommandHandler.cs"] = "whether the target already holds the role (a duplicate); authorizes nothing",
        ["GrantApplicationAccessCommandHandler.cs"] = "whether the target already holds the role (a re-invitation); authorizes nothing",
        ["GrantUserPermissionCommandHandler.cs"] = "whether the target already holds the permission (a duplicate); authorizes nothing",
        // OI-341: whether an account that loses its app would keep authority with neither password nor
        // app. It reads the account's own grants, or those of the account an administrator resets.
        ["PasswordOrAppGuard.cs"] = "refuses only: the grants of the account that would lose its app; authorizes nothing",
        // OI-223: the role and permission lists say which items their caller may
        // grant (canGrant), from the caller's own live grants read once per request.
        // A client hides what is false; the grant itself runs PermissionGrantGuard
        // again, behind its platform users: or roles: code.
        ["GetRolesQueryHandler.cs"] = "the caller's own grants, for which roles it may assign (canGrant); authorizes nothing (the assignment re-checks behind its platform gate)",
        ["GetPermissionsQueryHandler.cs"] = "the caller's own grants, for which permissions it may grant (canGrant); authorizes nothing (the grant re-checks behind its platform gate)",
        // S08 PR B: the reset reads the TARGET's platform permissions to hand them to
        // PermissionGrantGuard (no amplification). The actor's side is that guard's
        // live read, behind the platform users:reset-two-factor gate (pinned below).
        ["ResetUserTwoFactorCommandHandler.cs"] = "the target's grants, compared against the actor's by PermissionGrantGuard; gated by a platform code",
        // X12 PR B: who is TOLD that an account's second factor is hard-locked —
        // the administrators who could reset it. It reads grants to choose
        // recipients, grants nothing, and no token reaches it: an event does.
        // 2026-11-24 (PR #185): it also answers the signed-in administrator's own
        // two-factor status, whether anyone could reset them, as a warning.
        ["TwoFactorResetAdministrators.cs"] = "chooses who is told of a hard-locked factor, and tells an administrator whether anyone could reset their own; authorizes nothing (the reset re-checks behind its platform gate)",
        // OI-224: the account rules compare the actor's live platform grants with the
        // account's and count who holds *. They only ever refuse: every action they
        // gate sits behind its own platform users: code (the capability reads behind
        // users:read), and the account's own deletion, which has no code, reaches only
        // the last-administrator rule. OI-226: the same rules gate removing a
        // permission from a role, behind roles:update, and tell the role read (behind
        // roles:read) what its caller may remove.
        ["AccountActionPolicy.cs"] = "refuses only; every action it gates sits behind a platform users: or roles: code, or is the account's own deletion; its role read authorizes nothing",
    };

    private static IEnumerable<string> GrantReadCalls(string source) =>
        GrantReads.SelectMany(read =>
            Regex.Matches(source, $@"\b{read.Key.Name}\s+(\w+)\s*[,;)=]")
                .Select(declaration => declaration.Groups[1].Value)
                .Distinct()
                .SelectMany(receiver => read.Value
                    .Where(method => Regex.IsMatch(source, $@"\b{Regex.Escape(receiver)}\s*\.\s*{method}\s*\("))
                    .Select(method => $"{read.Key.Name}.{method}")));

    [Fact]
    public void EveryPlatformPermissionReader_IsListedWithItsReason()
    {
        var readers = Sources
            .Where(s => !GrantReadDefinitions.Contains(s.Name))
            .Where(s => GrantReadCalls(s.Source).Any())
            .Select(s => s.Name);

        readers.Should().BeEquivalentTo(PlatformReaders.Keys,
            "a new live reader of a user's roles or permissions must be listed with why a withheld token cannot use it");
    }

    [Fact]
    public void TheScannedReads_AreEveryMethodThatReadsAUsersGrants()
    {
        // A new grant-reading method on one of these interfaces must join the scan:
        // every method about a role or a permission that names a user or asks "has".
        foreach (var (type, scanned) in GrantReads)
        {
            var userGrantReads = type.GetMethods()
                .Select(method => method.Name)
                .Where(name => (name.Contains("Role", StringComparison.Ordinal) || name.Contains("Permission", StringComparison.Ordinal)
                                   || name.Contains("Grant", StringComparison.Ordinal))
                               && (name.Contains("User", StringComparison.Ordinal) || name.StartsWith("Has", StringComparison.Ordinal)))
                .Distinct();

            scanned.Should().BeEquivalentTo(userGrantReads, type.Name);
        }
    }

    /// <summary>
    /// The handlers that run PermissionGrantGuard, directly or through a policy below, and the
    /// platform code that gates each endpoint.
    /// </summary>
    private static readonly Dictionary<string, (string Controller, string Command, string Gate)> PermissionGrantGuardCallers = new()
    {
        ["CreateApiKeyCommandHandler.cs"] = ("ApiKeysController.cs", "CreateApiKeyCommand", "PermissionCodes.ApiKeys.Create"),
        // OI-128 PR B: rotation hands the old key's scopes to a fresh plain key.
        ["RotateApiKeyCommandHandler.cs"] = ("ApiKeysController.cs", "RotateApiKeyCommand", "PermissionCodes.ApiKeys.Rotate"),
        ["UpdateApplicationCommandHandler.cs"] = ("ApplicationsController.cs", "UpdateApplicationCommand", "PermissionCodes.Applications.Update"),
        ["CreateRoleCommandHandler.cs"] = ("RolesController.cs", "CreateRoleCommand", "PermissionCodes.Roles.Create"),
        ["GrantRolePermissionCommandHandler.cs"] = ("RolesController.cs", "GrantRolePermissionCommand", "PermissionCodes.Roles.Update"),
        ["AssignRoleCommandHandler.cs"] = ("UsersController.cs", "AssignRoleCommand", "PermissionCodes.Users.ManageRoles"),
        ["GrantUserPermissionCommandHandler.cs"] = ("UsersController.cs", "GrantUserPermissionCommand", "PermissionCodes.Users.ManagePermissions"),
        ["ResetUserTwoFactorCommandHandler.cs"] = ("UsersController.cs", "ResetUserTwoFactorCommand", "PermissionCodes.Users.ResetTwoFactor"),
        // OI-224 T6: granting application access with a role hands the role over.
        ["GrantApplicationAccessCommandHandler.cs"] = ("ApplicationsController.cs", "GrantApplicationAccessCommand", "PermissionCodes.Applications.Update"),
        // OI-341: a batch asks once, before the first person; each person's own command asks again.
        ["AssignRoleToUsersCommandHandler.cs"] = ("RolesController.cs", "AssignRoleToUsersCommand", "PermissionCodes.Users.ManageRoles"),
        ["GrantPermissionToUsersCommandHandler.cs"] = ("PermissionsController.cs", "GrantPermissionToUsersCommand", "PermissionCodes.Users.ManagePermissions"),
        // A role in the batch asks for users:manage-roles as well (pinned below).
        ["CreateUsersCommandHandler.cs"] = ("UsersController.cs", "CreateUsersCommand", "PermissionCodes.Users.Create"),
        ["CreateUsersWithWelcomeCommandHandler.cs"] = ("UsersController.cs", "CreateUsersWithWelcomeCommand", "PermissionCodes.Users.Create"),
    };

    /// <summary>
    /// Callers of PermissionGrantGuard that other handlers share, each with the handlers that
    /// inject it: the guard runs behind each of those handlers' gates. OI-128 PR B: what an API key
    /// may carry is asked the same way at creation and at rotation.
    /// </summary>
    private static readonly Dictionary<string, string[]> PermissionGrantGuardPolicies = new()
    {
        ["ApiKeyScopePolicy.cs"] = ["CreateApiKeyCommandHandler.cs", "RotateApiKeyCommandHandler.cs"],
        ["BulkAccountCreation.cs"] = ["CreateUsersCommandHandler.cs", "CreateUsersWithWelcomeCommandHandler.cs"],
    };

    /// <summary>
    /// Callers of PermissionGrantGuard that grant nothing, each with every consumer, none of
    /// which authorizes anything with the answer. X12 PR B: the recipients of a hard-locked
    /// factor's notice are the administrators the guard would let reset it; an event, not a
    /// request, reaches that consumer. PR #185 (2026-11-24): the signed-in account's own
    /// two-factor status asks whether anyone could reset ITS factor, for a warning on its
    /// security page; the account is the token's own, never a parameter. The reset itself
    /// runs the guard again, behind its own gate.
    /// </summary>
    private static readonly Dictionary<string, string[]> PermissionGrantGuardReadOnlyCallers = new()
    {
        ["TwoFactorResetAdministrators.cs"] =
        [
            "TwoFactorHardLockAdminNotificationEventHandler.cs",
            "GetTwoFactorStatusQueryHandler.cs",
        ],
    };

    /// <summary>
    /// REVIEW 185 F9: the two-factor status answers, from other accounts' grants, whether
    /// anyone could reset the asking account's second factor. That stays the account's own
    /// question only while one action sends the query, for the token's own user: never an
    /// identifier from the route, the body or the query string.
    /// </summary>
    /// <remarks>
    /// Deliberate break: a second sender in a scratch file. Not run on the implementing
    /// machine (2026-11-25), whose Smart App Control blocked the rebuilt test assembly;
    /// its patterns were checked against the controller's source instead.
    /// </remarks>
    [Fact]
    public void TheTwoFactorStatus_IsAskedOnlyForTheCallersOwnAccount()
    {
        const string send = "new GetTwoFactorStatusQuery(";
        Sources.Where(s => s.Source.Contains(send, StringComparison.Ordinal)).Select(s => s.Name)
            .Should().BeEquivalentTo(["TwoFactorController.cs"], "only the controller's own action sends the status query");

        var source = Source("TwoFactorController.cs");
        var call = source.IndexOf(send, StringComparison.Ordinal);
        var action = source.LastIndexOf("public async Task<IActionResult>", call, StringComparison.Ordinal);
        action.Should().BePositive("the query is sent from an action");
        var argument = Regex.Match(source[call..], @"^new GetTwoFactorStatusQuery\(\s*(\w+)\s*\)").Groups[1].Value;
        argument.Should().NotBeEmpty("the query takes one local");
        var body = source[action..call];
        body.Should().MatchRegex($@"\bvar\s+{argument}\s*=\s*GetCurrentUserId\(\)\s*;",
            "the account asked about is the token's own user");
        Regex.Matches(body, $@"\b{argument}\s*=(?!=)").Should().HaveCount(1, "nothing assigns it again before the send");
    }

    [Fact]
    public void PermissionGrantGuardCallers_AllSitBehindAPlatformCode()
    {
        // Injected: the guard is a constructor dependency of each caller.
        var callers = Sources
            .Where(s => Regex.IsMatch(s.Source, @"\bPermissionGrantGuard\s+\w+\s*[,)]"))
            .Select(s => s.Name);

        var throughPolicies = PermissionGrantGuardPolicies.Values.SelectMany(handlers => handlers).ToHashSet();
        callers.Should().BeEquivalentTo(PermissionGrantGuardCallers.Keys
            .Where(handler => !throughPolicies.Contains(handler))
            .Concat(PermissionGrantGuardPolicies.Keys)
            .Concat(PermissionGrantGuardReadOnlyCallers.Keys));

        foreach (var (policy, handlers) in PermissionGrantGuardPolicies)
        {
            var type = Path.GetFileNameWithoutExtension(policy);
            Sources
                .Where(s => Regex.IsMatch(s.Source, $@"\b{type}\s+\w+\s*[,)]"))
                .Select(s => s.Name)
                .Should().BeEquivalentTo(handlers, $"{policy} runs the guard only behind these handlers' gates");
        }

        foreach (var (caller, consumers) in PermissionGrantGuardReadOnlyCallers)
        {
            var type = Path.GetFileNameWithoutExtension(caller);
            Sources
                .Where(s => s.Name != caller && s.Name != "Program.cs" && Regex.IsMatch(s.Source, $@"\b{type}\b"))
                .Select(s => s.Name)
                .Should().BeEquivalentTo(consumers, $"{caller} grants nothing only while these consumers, which authorize nothing with its answer, are its only ones");
        }

        foreach (var (handler, (controller, command, gate)) in PermissionGrantGuardCallers)
        {
            var source = Source(controller);
            var call = source.IndexOf($"new {command}(", StringComparison.Ordinal);
            call.Should().BePositive($"{controller} sends {command}");

            // The attribute nearest above the action that sends the command.
            var attribute = source.LastIndexOf("[RequirePermission(", call, StringComparison.Ordinal);
            var action = source.LastIndexOf("public async Task<IActionResult>", call, StringComparison.Ordinal);
            attribute.Should().BeLessThan(action, $"{handler}'s endpoint carries its own gate");
            var nextAction = source.LastIndexOf("public async Task<IActionResult>", action - 1, StringComparison.Ordinal);
            attribute.Should().BeGreaterThan(nextAction, $"{handler}'s gate belongs to its own action");
            source[attribute..source.IndexOf(')', attribute)].Should().Contain(gate)
                .And.NotContain("PermissionCodes.Org.", "an org: code would open on org_perm alone");
        }

        Regex.Matches(
                Source("UsersController.cs"),
                @"if \(people\.Any\(person => person\.RoleId is not null\) && !HasPermissionClaim\(PermissionCodes\.Users\.ManageRoles\)\)")
            .Should().HaveCount(2, "a batch of new accounts gives a role only to whoever may give one");
    }

    [Fact]
    public void OrganizationGrantGuardCallers_PassTheTokensWord()
    {
        var callers = Sources
            .Where(s => Regex.IsMatch(s.Source, @"\bOrganizationGrantGuard\s+\w+\s*[,)]"))
            .Select(s => s.Name);

        callers.Should().BeEquivalentTo(
            ["OrganizationApplicationRoleCheck.cs", "GrantPermissionCommandHandler.cs", "GetAssignableAppRolesQueryHandler.cs"]);
        Source("OrganizationApplicationRoleCheck.cs").Should().Contain("            platformAuthorityInToken,\n");
        Source("GrantPermissionCommandHandler.cs").Should().Contain("request.PlatformAuthorityInToken,");
        Source("GetAssignableAppRolesQueryHandler.cs").Should().Contain("request.PlatformAuthorityInToken,");

        // The application-role check, in turn: the two request paths pass the token's
        // word. Acceptance passes true: the invitation was checked with the token's word
        // when it was sent, the role it names is fixed, and a re-check can only remove
        // that role, never add one (reasoned at ResolveApplicationRoleAsync).
        var roleCheckCallers = Sources
            .Where(s => Regex.IsMatch(s.Source, @"\bOrganizationApplicationRoleCheck\s+\w+\s*[,)]"))
            .Select(s => s.Name);

        roleCheckCallers.Should().BeEquivalentTo(
            ["AssignAppRoleCommandHandler.cs", "InviteMemberCommandHandler.cs", "AcceptInvitationCommandHandler.cs"]);
        Source("AssignAppRoleCommandHandler.cs").Should().Contain("request.PlatformAuthorityInToken,");
        Source("InviteMemberCommandHandler.cs").Should().Contain("request.PlatformAuthorityInToken,");
        Source("AcceptInvitationCommandHandler.cs").Should().Contain("platformAuthorityInToken: true,");

        var controller = Source("OrganizationsController.cs");
        Regex.Matches(controller, @"PlatformAuthorityInToken = HasAnyPermissionClaim\(\)").Should().HaveCount(4,
            "the two grant endpoints, the invitation and the application-role picker set it from the token");
    }
}
