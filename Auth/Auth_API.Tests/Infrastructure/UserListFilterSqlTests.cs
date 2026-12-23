using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Domain.ReadModels.Access;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;
using Dapper;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// The users list narrows the whole table, in the database. A filter that is accepted and not
/// applied answers with everyone, and the reader takes that for the filtered list, so each one is
/// pinned to the predicate and the value it must send. The SQL itself was run against a published
/// schema when it was written; these keep it from being dropped.
/// </summary>
public class UserListFilterSqlTests
{
    private static (string Sql, DynamicParameters Parameters) Where(UserListFilter filter)
    {
        var parameters = new DynamicParameters();
        return (UserListFilterSql.Where(filter, parameters), parameters);
    }

    [Fact]
    public void NoFilter_ReadsLiveAccountsAndNothingElse()
    {
        var (sql, parameters) = Where(new UserListFilter());

        sql.Should().Be("WHERE u.[IsDeleted] = 0");
        parameters.ParameterNames.Should().BeEmpty();
    }

    [Fact]
    public void DeletedAccounts_AreAddedOrAreAllThereIs_AndNeverCountAsAStatus()
    {
        Where(new UserListFilter { IncludeDeleted = true }).Sql.Should().Be("WHERE 1 = 1");
        Where(new UserListFilter { IncludeDeleted = true, Statuses = [UserStatus.Locked] }).Sql
            .Should().Be("WHERE (u.[IsDeleted] = 1 OR u.[Status] IN @Statuses)");
        Where(new UserListFilter { Statuses = [UserStatus.Locked] }).Sql
            .Should().Be("WHERE u.[IsDeleted] = 0 AND u.[Status] IN @Statuses", "a deleted account shows as deleted, not as locked");

        var (only, parameters) = Where(new UserListFilter { OnlyDeleted = true, Statuses = [UserStatus.Locked] });
        only.Should().Be("WHERE u.[IsDeleted] = 1");
        parameters.ParameterNames.Should().BeEmpty();
    }

    public static TheoryData<string, UserListFilter, string, string[]> Filters()
    {
        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var coverage = PermissionCoverage.Of(TestHelpers.CreatePermission(code: "users:read"), []);
        // The space keeps "ur." from matching inside "our.".
        return new()
        {
            { "search", new() { SearchTerm = "mia" }, "u.[FullName] LIKE @SearchPattern", ["SearchPattern"] },
            { "status", new() { Statuses = [UserStatus.Locked] }, "u.[Status] IN @Statuses", ["Statuses"] },
            { "role", new() { RoleId = id }, " ur.[RoleId] = @RoleId", ["RoleId"] },
            { "role through an organization", new() { RoleId = id }, "our.[RoleId] = @RoleId", ["RoleId"] },
            { "role of a membership", new() { RoleId = id }, "ou.[RoleId] = @RoleId", ["RoleId"] },
            { "permission", new() { Permission = coverage }, "up.[PermissionId] = @PermissionId", ["PermissionId", "PermissionApplicationId", "WildcardIds", "MembershipIds"] },
            { "application", new() { ApplicationId = id }, "aua.[ApplicationId] = @ApplicationId", ["ApplicationId"] },
            { "role in the application", new() { ApplicationId = id }, " ur.[ApplicationId] = @ApplicationId", ["ApplicationId"] },
            { "role in the application through an organization", new() { ApplicationId = id }, "our.[ApplicationId] = @ApplicationId", ["ApplicationId"] },
            { "signed in to the application", new() { ApplicationId = id }, "us.[ApplicationId] = @ApplicationId", ["ApplicationId"] },
            { "organization", new() { OrganizationId = id }, "ou.[OrganizationId] = @OrganizationId", ["OrganizationId"] },
            { "account type", new() { AccountType = AccountType.Team }, "t.[AccountType] = @AccountType", ["AccountType"] },
            { "two-factor", new() { TwoFactorEnabled = false }, "u.[IsTwoFactorEnabled] = @TwoFactorEnabled", ["TwoFactorEnabled"] },
            { "never signed in", new() { NeverSignedIn = true }, "u.[LastLoginUtc] IS NULL", [] },
            { "signed in at some point", new() { NeverSignedIn = false }, "u.[LastLoginUtc] IS NOT NULL", [] },
            { "no password", new() { HasPassword = false }, "u.[PasswordHash] IS NULL", [] },
            { "a password", new() { HasPassword = true }, "u.[PasswordHash] IS NOT NULL", [] },
            { "last sign-in from", new() { LastLoginFrom = now }, "u.[LastLoginUtc] >= @LastLoginFrom", ["LastLoginFrom"] },
            { "last sign-in before", new() { LastLoginBefore = now }, "u.[LastLoginUtc] < @LastLoginBefore", ["LastLoginBefore"] },
            { "created from", new() { CreatedFrom = now }, "u.[CreatedAt] >= @CreatedFrom", ["CreatedFrom"] },
            { "created before", new() { CreatedBefore = now }, "u.[CreatedAt] < @CreatedBefore", ["CreatedBefore"] },
            { "without a role", new() { WithoutRoleId = id }, "ur.[RoleId] = @WithoutRoleId", ["WithoutRoleId"] },
            { "without a permission", new() { WithoutPermissionId = id }, "up.[PermissionId] = @WithoutPermissionId", ["WithoutPermissionId"] },
        };
    }

    [Theory]
    [MemberData(nameof(Filters))]
    public void EachFilter_ReachesTheDatabase(string filter, UserListFilter value, string predicate, string[] names)
    {
        var (sql, parameters) = Where(value);

        sql.Should().StartWith("WHERE u.[IsDeleted] = 0").And.Contain(predicate, $"the {filter} filter narrows by it");
        parameters.ParameterNames.Should().BeEquivalentTo(names);
    }

    /// <summary>
    /// The two exclusions leave people out. Without the NOT they would offer only those who already
    /// have it, each of whom the assignment then refuses.
    /// </summary>
    [Fact]
    public void TheExclusions_AreNegated()
    {
        Where(new UserListFilter { WithoutRoleId = Guid.NewGuid() }).Sql
            .Should().Contain($"AND NOT {UserAccessSql.HoldsRoleAtItsOwnScope("u")}");
        Where(new UserListFilter { WithoutPermissionId = Guid.NewGuid() }).Sql
            .Should().Contain($"AND NOT {UserAccessSql.HasPermissionAtItsOwnScope("u")}");
    }

    /// <summary>
    /// OI-341: the two lists share everybody out. Whoever holds authority over the platform is in
    /// the team's, whatever the row says, and in no other.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the stored type alone, in either list.</remarks>
    [Fact]
    public void TheTeamAndTheUsers_AreEverybody_AndNobodyTwice()
    {
        Enum.GetValues<AccountType>().Should().BeEquivalentTo(
            [AccountType.Team, AccountType.User], "an account of a third type would be in neither list");

        var holders = UserAccessSql.PlatformAuthorityHolders;
        foreach (var (type, condition) in new[]
                 {
                     (AccountType.Team, "u.[Id] IN ( SELECT t.[Id] FROM [dbo].[Users] t"
                         + $" WHERE t.[AccountType] = @AccountType AND t.[IsDeleted] = 0 UNION ALL{holders})"),
                     (AccountType.User, "u.[AccountType] = @AccountType"
                         + " AND NOT EXISTS (SELECT 1 FROM @AuthorityHolders h WHERE h.[UserId] = u.[Id])"),
                 })
        {
            var (sql, parameters) = Where(new UserListFilter { AccountType = type });

            OneLine(sql).Should().Be(OneLine($"WHERE u.[IsDeleted] = 0 AND {condition}"));
            parameters.Get<int>("AccountType").Should().Be((int)type);
        }

        OneLine(UserListFilterSql.Gather(new UserListFilter { AccountType = AccountType.User })).Trim().Should().Be(OneLine(
            "DECLARE @AuthorityHolders TABLE ([UserId] UNIQUEIDENTIFIER NOT NULL PRIMARY KEY);"
            + $" INSERT INTO @AuthorityHolders ([UserId]) SELECT DISTINCT h.[UserId] FROM ({holders}) h;"));
    }

    private static string OneLine(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");

    /// <summary>
    /// Whom the users' list leaves out is asked once, before the count and the page. Asked inside them, it
    /// is asked again for every account a far page skips, and the export walks every page. The team's list
    /// asks in place: gathering first makes its first page wait when many hold authority.
    /// </summary>
    /// <remarks>Deliberate breaks, verified red: the holders asked inside the list; gathered for the team as well; sent without them.</remarks>
    [Theory]
    [InlineData(null, 0, 0)]
    [InlineData(AccountType.Team, 0, 2)]
    [InlineData(AccountType.User, 1, 0)]
    public async Task WhoHoldsAuthority_IsGatheredOnce_ForTheUsersAlone(AccountType? type, int gathered, int askedInPlace)
    {
        const string holders = "FROM [dbo].[UserRoles] ur"; // the first half of PlatformAuthorityHolders, as it is sent
        Times(UserAccessSql.PlatformAuthorityHolders, holders).Should().Be(1);
        var batch = (await ListCommandsAsync(new UserListFilter { AccountType = type }))[^1];

        var list = batch.IndexOf("SELECT COUNT(1)", StringComparison.Ordinal);
        Times(batch[..list], holders).Should().Be(gathered);
        Times(batch[list..], holders).Should().Be(askedInPlace);
        Times(batch[list..], "FROM @AuthorityHolders").Should().Be(gathered * 2, "the count and the page read the same ones");

        static int Times(string text, string part) => text.Split(part).Length - 1;
    }

    /// <summary>
    /// The deleted accounts of the team are in its list when the list shows deleted ones: the
    /// condition that keeps the read on the index of the account type goes with them.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void TheTeamsList_ThatShowsTheDeleted_GathersThemToo(bool includeDeleted, bool onlyDeleted) =>
        Where(new UserListFilter { AccountType = AccountType.Team, IncludeDeleted = includeDeleted, OnlyDeleted = onlyDeleted }).Sql
            .Should().Contain("t.[AccountType] = @AccountType").And.NotContain("t.[IsDeleted]");

    /// <summary>Which roles carry authority is read first, and handed to the page and to its count.</summary>
    /// <remarks>Deliberate break, verified red: the read dropped, which the server would refuse on every tab.</remarks>
    [Theory]
    [InlineData(null)]
    [InlineData(AccountType.Team)]
    [InlineData(AccountType.User)]
    public async Task TheRolesWithAuthority_AreReadFirst_OnlyForATab(AccountType? type) =>
        (await ListCommandsAsync(new UserListFilter { AccountType = type }))
            .Select(text => text == UserAccessSql.RolesWithPlatformAuthority)
            .Should().Equal(type is null ? [false] : [true, false]);

    /// <summary>What the list sends, in order.</summary>
    private static async Task<IReadOnlyList<string>> ListCommandsAsync(UserListFilter filter)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0);

        try
        {
            await Repository(db).GetPagedAsync(1, 20, filter, null, SortDirection.Asc, CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            // The recording connection serves no rows, so reading the count throws; the texts are what is asked about.
        }

        return db.Commands.Select(command => command.CommandText).ToList();
    }

    /// <summary>
    /// The Users tab of a role and of a permission: the status filter reached neither the page nor
    /// its count, so "Locked" searched the twenty rows on screen.
    /// </summary>
    [Theory]
    [InlineData("role")]
    [InlineData("permission")]
    public async Task TheStatusFilterOfAUsersTab_IsInThePageAndInItsCount(string tab)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0);
        IReadOnlyList<UserStatus> locked = [UserStatus.Locked];
        var coverage = PermissionCoverage.Of(TestHelpers.CreatePermission(code: "users:read"), []);

        // The recording connection serves no rows, so reading the count throws; the text is what is asked about.
        try
        {
            if (tab == "role")
            {
                await new RoleRepository(db).GetUsersPagedAsync(
                    Guid.NewGuid(), 1, 20, null, locked, null, SortDirection.Asc, CancellationToken.None);
            }
            else
            {
                await new PermissionRepository(db).GetUsersPagedAsync(
                    coverage, 1, 20, null, locked, null, SortDirection.Asc, CancellationToken.None);
            }
        }
        catch (InvalidOperationException) { }

        var command = db.Commands.Should().ContainSingle().Subject;
        command.CommandText.Split("u.[Status] IN").Should().HaveCount(3);
        command.Parameters.Where(parameter => parameter.Key.StartsWith("Statuses", StringComparison.Ordinal))
            .Should().ContainSingle().Which.Value.Should().Be((int)UserStatus.Locked);
    }

    /// <summary>A member added to the filter and forgotten here is a filter that silently does nothing.</summary>
    [Fact]
    public void EveryMemberOfTheFilter_IsCoveredAbove()
    {
        var covered = Filters()
            .Select(row => (UserListFilter)row[1])
            .SelectMany(filter => typeof(UserListFilter).GetProperties()
                .Where(property => !Equals(Shown(property.GetValue(filter)), Shown(property.GetValue(new UserListFilter()))))
                .Select(property => property.Name))
            .Append(nameof(UserListFilter.IncludeDeleted))
            .Append(nameof(UserListFilter.OnlyDeleted))
            .Distinct();

        covered.Should().BeEquivalentTo(typeof(UserListFilter).GetProperties().Select(property => property.Name));

        static object? Shown(object? value) => value is IReadOnlyList<UserStatus> list ? list.Count : value;
    }

    [Fact]
    public async Task ThePageAndItsCount_ReadTheSameFilter()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0);
        var act = () => Repository(db).GetPagedAsync(
            2, 20, new UserListFilter { TwoFactorEnabled = true }, null, SortDirection.Asc, CancellationToken.None);

        // The recording connection serves no rows, so reading the count throws; the text is what is asked about.
        try { await act(); } catch (InvalidOperationException) { }

        var statement = db.Commands.Should().ContainSingle().Subject.CommandText;
        statement.Split("u.[IsTwoFactorEnabled] = @TwoFactorEnabled").Should().HaveCount(3,
            "a filter on the page and not on the count would show page numbers that lead nowhere");
    }

    private static UserRepository Repository(RecordingDbConnectionFactory db) => new(
        db,
        TestHelpers.CreateOptions(new PasswordSettings()),
        Mock.Of<IIdentifierHasher>(),
        TestHelpers.CreateOptions(new AccountDeletionSettings()),
        Mock.Of<IPerUserCryptoService>(),
        Mock.Of<IOtpHasher>());

    /// <summary>
    /// The filter and the pages it stands for ask one definition. Deliberate break: write the
    /// EXISTS out again in one of these files.
    /// </summary>
    [Theory]
    [InlineData("RoleRepository.cs", "HoldsRoleDirectly", "HoldsRoleThroughOrganization")]
    [InlineData("ApplicationRepository.cs", "IsInvitedToApplication", "HoldsApplicationRoleDirectly", "HoldsApplicationRoleThroughOrganization")]
    [InlineData("UserListFilterSql.cs", "HoldsRoleDirectly", "HoldsRoleThroughOrganization", "CanUsePermission", "IsInvitedToApplication", "HoldsApplicationRoleDirectly", "HoldsApplicationRoleThroughOrganization")]
    public void TheUsersTabs_AndTheFilter_ShareTheirDefinitions(string fileName, params string[] definitions)
    {
        var source = ApiSourceScan.ProductionSources().Single(file => Path.GetFileName(file.File) == fileName).Source;

        foreach (var definition in definitions)
        {
            source.Should().Contain($"UserAccessSql.{definition}(\"u\")");
        }
    }

    [Fact]
    public void ThePermissionsUsersTab_ReadsTheGrantsTheFilterReads()
    {
        ApiSourceScan.ProductionSources().Single(file => Path.GetFileName(file.File) == "PermissionRepository.cs").Source
            .Should().Contain("FROM ({UserAccessSql.PermissionGrants}) g");
        UserAccessSql.CanUsePermission("u").Should().Contain(UserAccessSql.PermissionGrants);
    }

    /// <summary>
    /// A wildcard opens a permission only at the permission's own scope. Without these, <c>*</c>
    /// granted inside one application would be listed as authority over the platform. Deliberate
    /// break: drop a scope from any branch.
    /// </summary>
    [Fact]
    public void AWildcard_CountsOnlyAtThePermissionsScope_InEveryBranch()
    {
        var branches = UserAccessSql.PermissionGrants.Split("UNION ALL");
        branches.Should().HaveCount(5);

        foreach (var (branch, scope) in new[]
                 {
                     (branches[0], "SELECT up.[ApplicationId] INTERSECT SELECT @PermissionApplicationId"),
                     (branches[1], "SELECT oup.[ApplicationId] INTERSECT SELECT @PermissionApplicationId"),
                     (branches[3], "SELECT r.[ApplicationId] INTERSECT SELECT @PermissionApplicationId"),
                     (branches[3], "(r.[ApplicationId] IS NOT NULL OR ur.[ApplicationId] IS NULL)"),
                     (branches[4], "SELECT our.[ApplicationId] INTERSECT SELECT @PermissionApplicationId"),
                 })
        {
            branch.Should().Contain("IN @WildcardIds").And.Contain(scope);
        }

        branches[2].Should().Contain("rp.[PermissionId] IN @MembershipIds")
            .And.NotContain("@WildcardIds", "a membership yields org: codes only, whatever its role carries");
        branches.Should().OnlyContain(branch => branch.Contains("[ExpiresAt] > GETUTCDATE()") && branch.Contains("[IsActive] = 1"));
    }

    /// <summary>
    /// What an organization gives lasts as long as the membership, the organization and its
    /// subscription do. Judged by the grant row alone, members of a deactivated organization stayed
    /// listed as able to use what their tokens no longer carry. Deliberate break: drop the joins
    /// from either branch, or the organization's state from the membership's.
    /// </summary>
    [Fact]
    public void WhatAnOrganizationGives_CountsOnlyWhileTheOrganizationIsLive()
    {
        var branches = UserAccessSql.PermissionGrants.Split("UNION ALL");

        branches[1].Should().Contain("FROM [dbo].[OrganizationUserPermissions] oup"
            + OrganizationRepository.LiveOrganizationRoleJoinsSql.Replace("our.", "oup."));
        branches[2].Should().Contain("INNER JOIN [dbo].[Organizations] o ON o.[Id] = ou.[OrganizationId] AND o.[IsActive] = 1");
        branches[4].Should().Contain("ON our.[RoleId] = rp.[RoleId]" + OrganizationRepository.LiveOrganizationRoleJoinsSql);
    }
}
