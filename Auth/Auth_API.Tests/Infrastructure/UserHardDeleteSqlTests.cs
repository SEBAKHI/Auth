using System.Text.RegularExpressions;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// Guards the user hard-delete purge against schema drift.
///
/// Users is referenced by ~20 non-cascading foreign keys plus loose (FK-less)
/// user references in AuditLogs and NotificationOutbox, and in RevokedTokens,
/// which the purge leaves alone on purpose (X04: the user-level revocation the
/// callers write just before it must outlive every token it covers). The
/// purge in <c>UserRepository.HardDeleteAsync</c> must account for every one
/// of them: rows the user owns are deleted, actor references on records that
/// belong to other entities are reattributed, and Organizations ownership is
/// resolved at the application layer before the purge runs. These tests parse
/// the DACPAC schema for the authoritative FK list, so adding a new
/// Users-referencing table without extending the purge fails the build.
///
/// The repositories are Dapper + raw SQL and the test project has no database,
/// so the SQL text itself is the unit under test.
/// </summary>
public class UserHardDeleteSqlTests
{
    /// <summary>
    /// Organizations.OwnerId is intentionally not part of the purge SQL: the
    /// command handler resolves owned organizations first (blocking when other
    /// members depend on one, deleting sole-member ones), and the FK turns any
    /// gap into a 409 instead of an orphan.
    /// </summary>
    private static readonly HashSet<(string Table, string Column)> HandledOutsideThePurge =
    [
        ("Organizations", "OwnerId"),
    ];

    [Fact]
    public void EveryForeignKeyReferencingUsers_IsCoveredByThePurge()
    {
        var purgeSql = HardDeleteSql();
        var uncovered = new List<string>();

        foreach (var (table, column) in ForeignKeysReferencingUsers())
        {
            if (HandledOutsideThePurge.Contains((table, column)))
            {
                continue;
            }

            var deleted = new Regex(
                $@"DELETE\s+FROM\s+\[dbo\]\.\[{table}\][^;]*\[{column}\]\s*=\s*@Id",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            var reattributed = new Regex(
                $@"UPDATE\s+\[dbo\]\.\[{table}\]\s+SET\s+\[{column}\]",
                RegexOptions.IgnoreCase);

            if (!deleted.IsMatch(purgeSql) && !reattributed.IsMatch(purgeSql))
            {
                uncovered.Add($"{table}.{column}");
            }
        }

        uncovered.Should().BeEmpty(
            "every foreign key referencing Users must be deleted or reattributed by " +
            "HardDeleteAsync, otherwise the purge dies on SQL error 547 — extend the " +
            "purge SQL (or the handler) for these references");
    }

    [Fact]
    public void TheFirstFactorEmailCodes_AreFoundByTheScan_AndPurgedBeforeTheFactorRow()
    {
        // The scan above guards every table it finds; this one proves it finds the
        // table added for the code emailed before a first second factor, and that
        // the purge takes the code rows before the factor row — the order the bind
        // itself takes them in.
        ForeignKeysReferencingUsers().Should().Contain(("TwoFactorBindCodes", "UserId"));

        var purgeSql = HardDeleteSql();
        var codes = purgeSql.IndexOf("DELETE FROM [dbo].[TwoFactorBindCodes] WHERE [UserId] = @Id;", StringComparison.Ordinal);
        var factor = purgeSql.IndexOf("DELETE FROM [dbo].[TwoFactorAuth] WHERE [UserId] = @Id;", StringComparison.Ordinal);
        codes.Should().BePositive();
        factor.Should().BeGreaterThan(codes);
    }

    /// <summary>
    /// S20 (PK17): the two passkey tables are found by the scan, and purged before the account
    /// row, each behind its own existence so a purge on a database without them still runs.
    /// </summary>
    [Fact]
    public void ThePasskeyTables_AreFoundByTheScan_AndPurgedBehindTheirExistence()
    {
        ForeignKeysReferencingUsers().Should().Contain(("UserPasskeys", "UserId")).And.Contain(("WebAuthnChallenges", "UserId"));

        var purgeSql = Regex.Replace(HardDeleteSql(), @"\s+", " ");
        var passkeys = purgeSql.IndexOf("IF OBJECT_ID(N'[dbo].[UserPasskeys]', N'U') IS NOT NULL DELETE FROM [dbo].[UserPasskeys] WHERE [UserId] = @Id;", StringComparison.Ordinal);
        var challenges = purgeSql.IndexOf("IF OBJECT_ID(N'[dbo].[WebAuthnChallenges]', N'U') IS NOT NULL DELETE FROM [dbo].[WebAuthnChallenges] WHERE [UserId] = @Id;", StringComparison.Ordinal);
        var account = purgeSql.IndexOf("DELETE FROM [dbo].[Users] WHERE [Id] = @Id", StringComparison.Ordinal);

        passkeys.Should().BePositive();
        challenges.Should().BePositive();
        account.Should().BeGreaterThan(passkeys).And.BeGreaterThan(challenges);
    }

    /// <summary>
    /// OI-293 P3 (T8): who received an application's default role is found by the scan, and purged
    /// behind the table's existence, before the person's role rows (the order the grant takes them
    /// in) and before the account row.
    /// </summary>
    [Fact]
    public void TheDefaultRoleGrants_AreFoundByTheScan_AndPurgedBehindTheirExistence_BeforeTheRoles()
    {
        ForeignKeysReferencingUsers().Should().Contain(("ApplicationDefaultRoleGrants", "UserId"));

        var purgeSql = Regex.Replace(HardDeleteSql(), @"\s+", " ");
        var grants = purgeSql.IndexOf(
            "IF OBJECT_ID(N'[dbo].[ApplicationDefaultRoleGrants]', N'U') IS NOT NULL DELETE FROM [dbo].[ApplicationDefaultRoleGrants] WHERE [UserId] = @Id;",
            StringComparison.Ordinal);
        var roles = purgeSql.IndexOf("DELETE FROM [dbo].[UserRoles] WHERE [UserId] = @Id;", StringComparison.Ordinal);
        var account = purgeSql.IndexOf("DELETE FROM [dbo].[Users] WHERE [Id] = @Id", StringComparison.Ordinal);

        grants.Should().BePositive();
        roles.Should().BeGreaterThan(grants);
        account.Should().BeGreaterThan(grants);
    }

    /// <summary>
    /// OI-293 P5 (C8): a person's agreements that an application may act for them are found by the
    /// scan, and purged behind the table's existence before the account row.
    /// </summary>
    [Fact]
    public void TheDelegationConsents_AreFoundByTheScan_AndPurgedBehindTheirExistence_BeforeTheAccount()
    {
        ForeignKeysReferencingUsers().Should().Contain(("DelegationConsents", "UserId"));

        var purgeSql = Regex.Replace(HardDeleteSql(), @"\s+", " ");
        var consents = purgeSql.IndexOf(
            "IF OBJECT_ID(N'[dbo].[DelegationConsents]', N'U') IS NOT NULL DELETE FROM [dbo].[DelegationConsents] WHERE [UserId] = @Id;",
            StringComparison.Ordinal);
        var account = purgeSql.IndexOf("DELETE FROM [dbo].[Users] WHERE [Id] = @Id", StringComparison.Ordinal);

        consents.Should().BePositive();
        account.Should().BeGreaterThan(consents);
    }

    /// <summary>
    /// The saved views of the Users page: the person's own go, and the shared ones stay without an
    /// owner. In that order, behind the table's existence, before the account row: the other way
    /// round the second statement would find nothing to delete, and a private view would stay.
    /// </summary>
    [Fact]
    public void TheSavedViews_ThePersonsOwnAreDeleted_AndTheSharedOnesLoseTheirOwner()
    {
        ForeignKeysReferencingUsers().Should().Contain(("UserListViews", "OwnerId"));

        var purgeSql = Regex.Replace(HardDeleteSql(), @"\s+", " ");
        var views = purgeSql.IndexOf(
            "IF OBJECT_ID(N'[dbo].[UserListViews]', N'U') IS NOT NULL BEGIN " +
            "DELETE FROM [dbo].[UserListViews] WHERE [OwnerId] = @Id AND [IsShared] = 0; " +
            "UPDATE [dbo].[UserListViews] SET [OwnerId] = NULL WHERE [OwnerId] = @Id; END",
            StringComparison.Ordinal);
        var account = purgeSql.IndexOf("DELETE FROM [dbo].[Users] WHERE [Id] = @Id", StringComparison.Ordinal);

        views.Should().BePositive();
        account.Should().BeGreaterThan(views);
    }

    [Fact]
    public void OrganizationsOwnership_IsResolvedByTheSharedGuard()
    {
        var guard = File.ReadAllText(Path.Combine(
            SolutionDirectory(), "Auth.Application", "Features", "Users",
            "Common", "OwnedOrganizationDeletionGuard.cs"));

        guard.Should().Contain("GetByOwnerAsync",
            "the shared guard must resolve owned organizations before any purge; " +
            "Organizations.OwnerId is exempted from the purge SQL on that basis");
        guard.Should().Contain("GetMemberCountsAsync",
            "owned organizations with other members must block the purge");

        foreach (var handlerPath in new[]
        {
            Path.Combine("DeleteUser", "DeleteUserCommandHandler.cs"),
            Path.Combine("HardDeleteUser", "HardDeleteUserCommandHandler.cs")
        })
        {
            var handler = File.ReadAllText(Path.Combine(
                SolutionDirectory(), "Auth.Application", "Features", "Users", handlerPath));
            handler.Should().Contain("OwnedOrganizationDeletionGuard",
                $"{handlerPath} must apply the owned-organization rule through the shared guard");
        }
    }

    [Theory]
    [InlineData(@"UPDATE\s+\[dbo\]\.\[AuditLogs\]\s+SET\s+\[UserId\]\s*=\s*NULL,\s*\[OldValues\]\s*=\s*NULL,\s*\[NewValues\]\s*=\s*NULL,\s*\[Details\]\s*=\s*NULL,\s*\[IpAddress\]\s*=\s*NULL,\s*\[UserAgent\]\s*=\s*NULL\s+WHERE\s+\[UserId\]\s*=\s*@Id",
        "audit rows about the user must be anonymized in place (identity and PII payloads stripped), never deleted")]
    [InlineData(@"UPDATE\s+\[dbo\]\.\[AuditLogs\]\s+SET\s+\[PerformedBy\]\s*=\s*@SystemUserId,\s*\[IpAddress\]\s*=\s*NULL,\s*\[UserAgent\]\s*=\s*NULL\s+WHERE\s+\[PerformedBy\]\s*=\s*@Id",
        "audit rows the user performed must be reattributed to the system account with their IP/agent stripped")]
    [InlineData(@"UPDATE\s+\[dbo\]\.\[LoginAttempts\]\s+SET\s+\[UserId\]\s*=\s*NULL,\s*\[Username\]\s*=\s*N'\[deleted\]',\s*\[IpAddress\]\s*=\s*N'0\.0\.0\.0',\s*\[UserAgent\]\s*=\s*NULL,\s*\[SourceKey\]\s*=\s*NULL,\s*\[SourceWideKey\]\s*=\s*NULL\s+WHERE\s+\[UserId\]\s*=\s*@Id\s+OR\s+\[Username\]\s*=\s*@Email\s+OR\s+\[Username\]\s*=\s*@Username",
        "login attempts must be anonymized (fraud signal retained within retention, identity stripped) — " +
        "including IpAddress and UserAgent, which the published policy promises are de-identified " +
        "immediately and which a UserId/Username-only update left intact for a further 365 days, and " +
        "the two source keys (OI-326 PR E), an IPv4 one being the address itself")]
    [InlineData(@"DELETE\s+FROM\s+\[dbo\]\.\[AuthorizationRequests\]\s+WHERE\s+\[CompletedByUserId\]\s*=\s*@Id",
        "a pending request the user's sign-in completed names the user beside the network's key, with no " +
        "foreign key the drift guard could see (OI-326 PR E)")]
    [InlineData(@"DELETE\s+FROM\s+\[dbo\]\.\[NotificationOutbox\]\s+WHERE\s+\[RecipientUserId\]\s*=\s*@Id\s+OR\s+\[Recipient\]\s*=\s*@Email",
        "queued notifications addressed to the user must be purged")]
    [InlineData(@"DELETE\s+FROM\s+\[dbo\]\.\[AccountDeletionVerifications\]\s+WHERE\s+\[UserId\]\s*=\s*@Id",
        "deletion re-auth OTP rows are Class A and must be purged with the account")]
    public void LooseUserReferences_AreCoveredByThePurge(string pattern, string because)
    {
        new Regex(pattern, RegexOptions.IgnoreCase).IsMatch(HardDeleteSql())
            .Should().BeTrue(because);
    }

    /// <summary>
    /// X04 (ARR-0393): the permanent deletes revoke every credential just before the purge, and
    /// the user-level entry that writes must outlive every access token issued before it (the
    /// revocation horizon). A DELETE here removed the very row just queued, so after the next
    /// restart those tokens were accepted again. The store's own purge removes it later.
    /// </summary>
    /// <remarks>Deliberate break: put the DELETE back; this turns red.</remarks>
    [Fact]
    public void RevokedTokens_AreLeftToTheirOwnPurge()
    {
        new Regex(@"(DELETE|UPDATE|MERGE)\s+(FROM\s+)?\[dbo\]\.\[RevokedTokens\]", RegexOptions.IgnoreCase)
            .IsMatch(HardDeleteSql())
            .Should().BeFalse("the revocation written before the purge must survive it");
    }

    /// <summary>
    /// Rows bound to the account by IDENTIFIER rather than by user id. They have
    /// no foreign key, so the schema-drift guard above cannot see them: each one
    /// is asserted explicitly here.
    ///
    /// This class is the reason a finite identifier-reservation window is unsafe
    /// without them. While a deleted address can never be re-registered, an
    /// untouched row is "only" surviving PII; the moment the reservation is
    /// bounded, the next holder of that address inherits it — a pending
    /// organization invitation binds on the e-mail string, not on a user id, so
    /// inheriting one is a membership grant, not a privacy leak.
    /// </summary>
    [Theory]
    [InlineData(@"DELETE\s+FROM\s+\[dbo\]\.\[OrganizationInvitations\]\s+WHERE\s+\[InvitedBy\]\s*=\s*@Id\s+OR\s+\[Email\]\s*=\s*@Email",
        "invitations ADDRESSED TO the destroyed identifier must be purged, not only those the user sent: " +
        "RegisterWithInvitation creates the account from invitation.Email, so a surviving Pending row is an " +
        "organization membership waiting for whoever next holds that address")]
    [InlineData(@"DELETE\s+FROM\s+\[dbo\]\.\[NotificationOutbox\]\s+WHERE\s+\[RecipientUserId\]\s*=\s*@Id\s+OR\s+\[Recipient\]\s*=\s*@Email",
        "outbox rows queued before the account existed carry a NULL RecipientUserId, so the address must be " +
        "matched too — Recipient, Subject and BodyHtml hold rendered personal data")]
    [InlineData(@"\[Username\]\s*=\s*@Email\s+OR\s+\[Username\]\s*=\s*@Username",
        "LoginAttempts.Username holds the ATTEMPTED identifier: attempts that never resolved to an account " +
        "keep the e-mail in clear text under a NULL UserId and are missed by a UserId-only predicate")]
    [InlineData(@"DELETE\s+FROM\s+\[dbo\]\.\[PendingRegistrations\]\s+WHERE\s+\[Email\]\s*=\s*@Email",
        "PendingRegistrations has no foreign key to Users on purpose (the row exists before the account does), " +
        "so the FK guard cannot see it; it is bound to the address in clear text and must be purged by it, " +
        "or the next holder of the address inherits a redeemable code")]
    public void IdentifierBoundRows_AreCoveredByThePurge(string pattern, string because)
    {
        new Regex(pattern, RegexOptions.IgnoreCase).IsMatch(HardDeleteSql())
            .Should().BeTrue(because);
    }

    /// <remarks>
    /// OI-231: member removal and application-role assignment hold the membership row
    /// before the grant rows. The purge takes them in the same order, so it waits behind
    /// either one instead of deadlocking. Deliberate break: delete the grants first again.
    /// </remarks>
    [Fact]
    public void OrganizationMemberships_AreDeletedBeforeTheirGrants()
    {
        var sql = HardDeleteSql();

        var membership = sql.IndexOf("DELETE FROM [dbo].[OrganizationUsers] WHERE [UserId] = @Id;", StringComparison.Ordinal);
        var roles = sql.IndexOf("DELETE FROM [dbo].[OrganizationUserRoles] WHERE [UserId] = @Id;", StringComparison.Ordinal);
        var permissions = sql.IndexOf("DELETE FROM [dbo].[OrganizationUserPermissions] WHERE [UserId] = @Id;", StringComparison.Ordinal);

        membership.Should().BePositive();
        roles.Should().BeGreaterThan(membership, "the membership row is locked before the role rows");
        permissions.Should().BeGreaterThan(roles, "then the permission rows, as RemoveMemberAsync takes them");
    }

    [Fact]
    public void PendingRegistrations_AreDeletedBeforeTheAccountRow()
    {
        // The completion step holds the pending row and then inserts into
        // Users; the purge holds the Users row from its first statement. Taking
        // the pending rows before the Users delete keeps the purge inside the
        // one lock order both paths share.
        var sql = HardDeleteSql();

        var pending = sql.IndexOf("DELETE FROM [dbo].[PendingRegistrations]", StringComparison.Ordinal);
        var users = sql.IndexOf("DELETE FROM [dbo].[Users]", StringComparison.Ordinal);

        pending.Should().BePositive();
        users.Should().BeGreaterThan(pending, "the account row goes last");
    }

    [Fact]
    public void Purge_PassesTheIdentifiersItMatchesOn()
    {
        var purgeSql = HardDeleteSql();

        purgeSql.Should().Contain("@Email",
            "the identifier-bound predicates need the account's own e-mail as a parameter");
        purgeSql.Should().Contain("@Username",
            "the LoginAttempts predicate needs the account's own username as a parameter");

        new Regex(@"Email\s*=\s*identifiers\.NormalizedEmail\.ToLowerInvariant\(\)")
            .IsMatch(purgeSql).Should().BeTrue(
                "the e-mail parameter must be the lower-invariant form, which is what Email.Value stores in " +
                "OrganizationInvitations.Email and NotificationOutbox.Recipient — passing NormalizedEmail " +
                "(upper-invariant) would silently match nothing under a case-sensitive collation");
    }

    [Fact]
    public void Purge_WritesTheTombstoneWithTheReservationDigestAndKeyVersion()
    {
        var purgeSql = HardDeleteSql();

        new Regex(@"MERGE\s+\[dbo\]\.\[AccountDeletionTombstones\]", RegexOptions.IgnoreCase)
            .IsMatch(purgeSql).Should().BeTrue(
                "destruction must write the tombstone idempotently before anything is removed");
        purgeSql.Should().ContainAll("@EmailHash", "@PolicyVersion", "@KeyVersion");

        purgeSql.Should().NotContain("@UsernameHash",
            "the username reservation was removed: nothing ever read it, the username is derived rather " +
            "than chosen by the user, and writing it stored a second identifier of a person for a check " +
            "that did not exist");
    }

    [Fact]
    public void Tombstone_CarriesAKeyVersion_SoTheIdentifierKeyCanEverBeRotated()
    {
        var ddl = File.ReadAllText(Path.Combine(
            SolutionDirectory(), "Auth_DB", "dbo", "Tables", "Security", "AccountDeletionTombstones.sql"));

        ddl.Should().Contain("[KeyVersion]",
            "without a key version, digests written under an old key are indistinguishable from current " +
            "ones, so the permanent-by-necessity key could never be rotated");
        ddl.Should().NotContain("[UsernameHash]",
            "the column and its index were removed along with the unread username reservation");
        ddl.Should().Contain("IX_AccountDeletionTombstones_DeletedAtUtc",
            "the retention sweep deletes by DeletedAtUtc and needs an index to do it");
    }

    [Fact]
    public void Purge_NeverDeletesLogsOrDestructionEvidence()
    {
        var purgeSql = HardDeleteSql();

        new Regex(@"DELETE\s+FROM\s+\[dbo\]\.\[(AuditLogs|LoginAttempts|AccountDeletionRequests|AccountDeletionTombstones)\]",
                RegexOptions.IgnoreCase)
            .IsMatch(purgeSql).Should().BeFalse(
                "the audit/login history is anonymized (Class B/C), and deletion requests and tombstones " +
                "are destruction evidence. Their disposal belongs to the retention sweep on a declared " +
                "schedule, never to the purge — a tombstone deleted here would release the identifier at " +
                "the very moment it is supposed to start being reserved");
    }

    [Fact]
    public void UsersRow_IsDeletedLast_AndOnlyWhenStillSoftDeleted()
    {
        var purgeSql = HardDeleteSql();

        var finalDelete = new Regex(
            @"DELETE\s+FROM\s+\[dbo\]\.\[Users\]\s+WHERE\s+\[Id\]\s*=\s*@Id\s+AND\s+\[IsDeleted\]\s*=\s*1",
            RegexOptions.IgnoreCase);
        finalDelete.IsMatch(purgeSql).Should().BeTrue(
            "the account row must only be removed while still flagged deleted — " +
            "the predicate is the last in-database guard against purging a live account");

        var match = finalDelete.Match(purgeSql);
        purgeSql[(match.Index + match.Length)..].Should().NotContain("DELETE FROM",
            "the Users row must be the final delete so child rows never outlive it");
    }

    [Fact]
    public void Purge_VerifiesEligibilityUnderAnUpdateLock()
    {
        var repository = ReadPersistenceFile("UserRepository.cs");

        new Regex(@"WITH\s+\(UPDLOCK,\s*HOLDLOCK\)\s+WHERE\s+\[Id\]\s*=\s*@Id\s+AND\s+\[IsDeleted\]\s*=\s*1",
                RegexOptions.IgnoreCase)
            .IsMatch(repository).Should().BeTrue(
                "HardDeleteAsync must re-verify the soft-deleted flag inside the " +
                "transaction under an update lock, so a concurrent write cannot race " +
                "a live account into the purge");
    }

    /// <summary>
    /// Parses every table definition in the DACPAC project for foreign keys
    /// that reference [dbo].[Users], returning (table, referencing column).
    /// </summary>
    private static IReadOnlyList<(string Table, string Column)> ForeignKeysReferencingUsers()
    {
        var tablesDirectory = Path.Combine(SolutionDirectory(), "Auth_DB", "dbo", "Tables");
        var foreignKey = new Regex(
            @"FOREIGN\s+KEY\s*\(\[(?<column>\w+)\]\)\s*REFERENCES\s+\[dbo\]\.\[Users\]",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        var references = new List<(string, string)>();
        foreach (var file in Directory.EnumerateFiles(tablesDirectory, "*.sql", SearchOption.AllDirectories))
        {
            var table = Path.GetFileNameWithoutExtension(file);
            foreach (System.Text.RegularExpressions.Match match in foreignKey.Matches(File.ReadAllText(file)))
            {
                if (!string.Equals(table, "Users", StringComparison.OrdinalIgnoreCase))
                {
                    references.Add((table, match.Groups["column"].Value));
                }
            }
        }

        references.Should().NotBeEmpty("the schema parse found no Users foreign keys — the pattern is broken");
        return references;
    }

    /// <summary>Extracts the HardDeleteAsync method body from the repository source.</summary>
    private static string HardDeleteSql()
    {
        var repository = ReadPersistenceFile("UserRepository.cs");

        var start = repository.IndexOf("HardDeleteAsync", StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1, "UserRepository must implement HardDeleteAsync");

        var end = repository.IndexOf("transaction.Commit", start, StringComparison.Ordinal);
        end.Should().BeGreaterThan(start, "HardDeleteAsync must commit its transaction");

        return repository[start..end];
    }

    private static string ReadPersistenceFile(string fileName) =>
        File.ReadAllText(Path.Combine(
            SolutionDirectory(), "Auth.Infrastructure", "Persistence", fileName));

    private static string SolutionDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Auth.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Auth.sln not found above the test output directory.");
    }
}
