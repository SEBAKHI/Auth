using System.Data;
using System.Text;
using Auth.Domain.Enums;
using Auth.Domain.ReadModels.Access;
using Dapper;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Turns a <see cref="UserListFilter"/> into the WHERE clause of a list over <c>[dbo].[Users] u</c>
/// and binds its values. Only what the filter sets is emitted, so an unfiltered list reads nothing
/// but <c>Users</c>. The text is composed from fixed fragments; every value is a parameter.
/// </summary>
internal static class UserListFilterSql
{
    /// <summary>
    /// What a list's batch does first, before its count and its page: nothing, except for the list of
    /// the people who use the applications, which leaves out everyone with authority over the
    /// platform. They are gathered here once: asked inside the list, they are asked again for every
    /// account a far page skips.
    /// </summary>
    /// <remarks>
    /// The team's list asks for them in place. Its first page needs only a few of them, and gathering
    /// them all first makes it wait when many hold authority.
    /// </remarks>
    public static string Gather(UserListFilter filter) => filter.AccountType != AccountType.User ? string.Empty : $@"
            DECLARE @AuthorityHolders TABLE ([UserId] UNIQUEIDENTIFIER NOT NULL PRIMARY KEY);
            INSERT INTO @AuthorityHolders ([UserId])
            SELECT DISTINCT h.[UserId] FROM ({UserAccessSql.PlatformAuthorityHolders}) h;";

    /// <summary>The WHERE clause. It reads what <see cref="Gather"/> gathered, so the batch starts with that.</summary>
    public static string Where(UserListFilter filter, DynamicParameters parameters)
    {
        // A deleted account shows as deleted, not as its stored status, so the two are separate:
        // the statuses pick among the live ones, and the deleted ones are added or are all there is.
        var where = new StringBuilder((filter.OnlyDeleted, filter.IncludeDeleted, filter.Statuses.Count > 0) switch
        {
            (true, _, _) => "WHERE u.[IsDeleted] = 1",
            (_, true, true) => "WHERE (u.[IsDeleted] = 1 OR u.[Status] IN @Statuses)",
            (_, true, false) => "WHERE 1 = 1",
            (_, _, true) => "WHERE u.[IsDeleted] = 0 AND u.[Status] IN @Statuses",
            _ => "WHERE u.[IsDeleted] = 0",
        });

        void And(string predicate) => where.Append("\n              AND ").Append(predicate);

        if (!string.IsNullOrEmpty(filter.SearchTerm))
        {
            And(UserSearchSql.Matches("u"));
            parameters.Add("SearchPattern", $"%{filter.SearchTerm}%");
        }

        if (filter.Statuses.Count > 0 && !filter.OnlyDeleted)
        {
            parameters.Add("Statuses", StatusValues(filter.Statuses));
        }

        if (filter.RoleId is { } roleId)
        {
            And($"({UserAccessSql.HoldsRoleDirectly("u")} OR {UserAccessSql.HoldsRoleThroughOrganization("u")})");
            parameters.Add("RoleId", roleId);
        }

        if (filter.Permission is { } permission)
        {
            And(UserAccessSql.CanUsePermission("u"));
            AddCoverage(parameters, permission);
        }

        if (filter.ApplicationId is { } applicationId)
        {
            And($"({UserAccessSql.IsInvitedToApplication("u")} OR {UserAccessSql.HoldsApplicationRoleDirectly("u")} OR {UserAccessSql.HoldsApplicationRoleThroughOrganization("u")} OR {UserAccessSql.HasSignedInToApplication("u")})");
            parameters.Add("ApplicationId", applicationId);
        }

        if (filter.OrganizationId is { } organizationId)
        {
            And(UserAccessSql.IsMemberOfOrganization("u"));
            parameters.Add("OrganizationId", organizationId);
        }

        if (filter.AccountType is { } accountType)
        {
            // User.ListedAs, as SQL: an administrator is in the team's list, whatever the row says.
            // The team is a set of accounts, not a question asked of each: written as an OR of the two,
            // the first page walks everybody by date to find a handful. The index on the type holds live
            // accounts only, so a list without the deleted ones says so here as well.
            var live = filter.IncludeDeleted || filter.OnlyDeleted ? "" : " AND t.[IsDeleted] = 0";
            And(accountType == AccountType.Team
                ? $@"u.[Id] IN (
                    SELECT t.[Id] FROM [dbo].[Users] t WHERE t.[AccountType] = @AccountType{live}
                    UNION ALL{UserAccessSql.PlatformAuthorityHolders})"
                : "u.[AccountType] = @AccountType AND NOT EXISTS (SELECT 1 FROM @AuthorityHolders h WHERE h.[UserId] = u.[Id])");
            parameters.Add("AccountType", (int)accountType);
        }

        if (filter.TwoFactorEnabled is { } twoFactorEnabled)
        {
            And("u.[IsTwoFactorEnabled] = @TwoFactorEnabled");
            parameters.Add("TwoFactorEnabled", twoFactorEnabled);
        }

        if (filter.NeverSignedIn is { } never)
        {
            And(never ? "u.[LastLoginUtc] IS NULL" : "u.[LastLoginUtc] IS NOT NULL");
        }

        if (filter.HasPassword is { } hasPassword)
        {
            And(hasPassword ? "u.[PasswordHash] IS NOT NULL" : "u.[PasswordHash] IS NULL");
        }

        // DateTime2, because Dapper sends a DateTime as DATETIME and rounds it to 3 ms.
        void AndInstant(DateTime? value, string predicate, string name)
        {
            if (value is null) return;
            And(predicate);
            parameters.Add(name, value.Value, DbType.DateTime2);
        }

        AndInstant(filter.LastLoginFrom, "u.[LastLoginUtc] >= @LastLoginFrom", "LastLoginFrom");
        AndInstant(filter.LastLoginBefore, "u.[LastLoginUtc] < @LastLoginBefore", "LastLoginBefore");
        AndInstant(filter.CreatedFrom, "u.[CreatedAt] >= @CreatedFrom", "CreatedFrom");
        AndInstant(filter.CreatedBefore, "u.[CreatedAt] < @CreatedBefore", "CreatedBefore");

        if (filter.WithoutRoleId is { } withoutRoleId)
        {
            And($"NOT {UserAccessSql.HoldsRoleAtItsOwnScope("u")}");
            parameters.Add("WithoutRoleId", withoutRoleId);
        }

        if (filter.WithoutPermissionId is { } withoutPermissionId)
        {
            And($"NOT {UserAccessSql.HasPermissionAtItsOwnScope("u")}");
            parameters.Add("WithoutPermissionId", withoutPermissionId);
        }

        return where.ToString();
    }

    /// <summary>
    /// The status filter of every list of users, as an AND over <c>u</c>; empty when no status is
    /// asked for. Bind <c>@Statuses</c> to <see cref="StatusValues"/>.
    /// </summary>
    public static string AndStatus(IReadOnlyList<UserStatus> statuses) =>
        statuses.Count == 0 ? string.Empty : "AND u.[Status] IN @Statuses";

    /// <summary>The stored numbers: Dapper sends an enum inside a list as one only when asked.</summary>
    public static int[] StatusValues(IReadOnlyList<UserStatus> statuses) =>
        statuses.Select(status => (int)status).Distinct().ToArray();

    /// <summary>Binds the parameters that the permission predicates of <see cref="UserAccessSql"/> read.</summary>
    public static void AddCoverage(DynamicParameters parameters, PermissionCoverage coverage)
    {
        parameters.Add("PermissionId", coverage.PermissionId);
        parameters.Add("PermissionApplicationId", coverage.ApplicationId, DbType.Guid);
        parameters.Add("WildcardIds", coverage.WildcardIds);
        parameters.Add("MembershipIds", coverage.MembershipIds);
    }
}
