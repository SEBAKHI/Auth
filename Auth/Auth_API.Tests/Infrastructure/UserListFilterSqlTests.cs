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
        return new()
        {
            { "search", new() { SearchTerm = "mia" }, "u.[FullName] LIKE @SearchPattern", ["SearchPattern"] },
            { "status", new() { Statuses = [UserStatus.Locked] }, "u.[Status] IN @Statuses", ["Statuses"] },
            { "role", new() { RoleId = id }, "[dbo].[UserRoles]", ["RoleId"] },
            { "role through an organization", new() { RoleId = id }, "[dbo].[OrganizationUserRoles]", ["RoleId"] },
            { "permission", new() { Permission = coverage }, "[dbo].[UserPermissions]", ["PermissionId", "PermissionApplicationId", "WildcardIds", "MembershipIds"] },
            { "application", new() { ApplicationId = id }, "[dbo].[ApplicationUserAccess]", ["ApplicationId"] },
            { "signed in to the application", new() { ApplicationId = id }, "[dbo].[UserSessions]", ["ApplicationId"] },
            { "organization", new() { OrganizationId = id }, "[dbo].[OrganizationUsers]", ["OrganizationId"] },
            { "two-factor", new() { TwoFactorEnabled = false }, "u.[IsTwoFactorEnabled] = @TwoFactorEnabled", ["TwoFactorEnabled"] },
            { "never signed in", new() { NeverSignedIn = true }, "u.[LastLoginUtc] IS NULL", [] },
            { "signed in at some point", new() { NeverSignedIn = false }, "u.[LastLoginUtc] IS NOT NULL", [] },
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
        var repository = new UserRepository(
            db,
            TestHelpers.CreateOptions(new PasswordSettings()),
            Mock.Of<IIdentifierHasher>(),
            TestHelpers.CreateOptions(new AccountDeletionSettings()),
            Mock.Of<IPerUserCryptoService>(),
            Mock.Of<IOtpHasher>());
        var act = () => repository.GetPagedAsync(
            2, 20, new UserListFilter { TwoFactorEnabled = true }, null, SortDirection.Asc, CancellationToken.None);

        // The recording connection serves no rows, so reading the count throws; the text is what is asked about.
        try { await act(); } catch (InvalidOperationException) { }

        var statement = db.Commands.Should().ContainSingle().Subject.CommandText;
        statement.Split("u.[IsTwoFactorEnabled] = @TwoFactorEnabled").Should().HaveCount(3,
            "a filter on the page and not on the count would show page numbers that lead nowhere");
    }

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
                     (branches[3], "(@PermissionApplicationId IS NOT NULL OR ur.[ApplicationId] IS NULL)"),
                     (branches[4], "SELECT our.[ApplicationId] INTERSECT SELECT @PermissionApplicationId"),
                 })
        {
            branch.Should().Contain("IN @WildcardIds").And.Contain(scope);
        }

        branches[2].Should().Contain("rp.[PermissionId] IN @MembershipIds")
            .And.NotContain("@WildcardIds", "a membership yields org: codes only, whatever its role carries");
        branches.Should().OnlyContain(branch => branch.Contains("[ExpiresAt] > GETUTCDATE()") && branch.Contains("[IsActive] = 1"));
    }
}
