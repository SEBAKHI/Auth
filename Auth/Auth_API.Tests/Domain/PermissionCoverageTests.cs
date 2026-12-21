using Auth.Domain.Entities;
using Auth.Domain.ReadModels.Access;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Domain;

/// <summary>
/// Who can use a permission is asked of its own row and of every wildcard that covers it. The
/// holders of <c>*</c> were missing from a permission's Users tab, so the most powerful accounts
/// were the ones an administrator could not see there.
/// </summary>
public class PermissionCoverageTests
{
    private static Permission Stored(string code, Guid? applicationId = null) =>
        TestHelpers.CreatePermission(code: code, applicationId: applicationId, isWildcard: code.EndsWith('*'));

    [Fact]
    public void Of_AnAction_IsCoveredByItsOwnFamilyAndTheGlobalWildcard_AndByNoOther()
    {
        var read = Stored("users:read");
        var family = Stored("users:*");
        var everything = Stored("*");
        var otherFamily = Stored("roles:*");

        var coverage = PermissionCoverage.Of(read, [read, family, everything, otherFamily, Stored("users:delete")]);

        coverage.PermissionId.Should().Be(read.Id);
        coverage.WildcardIds.Should().BeEquivalentTo([family.Id, everything.Id]);
    }

    [Fact]
    public void Of_AWildcard_DoesNotListItself()
    {
        var family = Stored("users:*");
        var everything = Stored("*");

        PermissionCoverage.Of(family, [family, everything]).WildcardIds.Should().Equal([everything.Id]);
    }

    [Fact]
    public void Of_ACodeStoredBeforeTheFormatWasEnforced_CoversNothing()
    {
        // "*:*" stripped of its ":*" would read as the global wildcard.
        var malformed = Stored("*:*");

        PermissionCoverage.Of(Stored("users:read"), [malformed]).WildcardIds.Should().BeEmpty();
    }

    [Fact]
    public void Of_ReadsAWildcardFromItsCode_NotFromTheStoredFlag()
    {
        // Every permission check reads the code; a row whose flag disagrees still grants.
        var unflagged = TestHelpers.CreatePermission(code: "users:*", isWildcard: false);

        PermissionCoverage.Of(Stored("users:read"), [unflagged]).WildcardIds.Should().Equal([unflagged.Id]);
    }

    [Fact]
    public void Of_KeepsThePermissionsOwnScope()
    {
        var application = Guid.NewGuid();

        PermissionCoverage.Of(Stored("crm:leads:read", application), []).ApplicationId.Should().Be(application);
        PermissionCoverage.Of(Stored("users:read"), []).ApplicationId.Should().BeNull();
    }

    [Fact]
    public void Of_AMembership_CarriesOrganizationCodesOnly()
    {
        var members = Stored("org:members:read");
        var organization = Stored("org:*");
        var everything = Stored("*");

        PermissionCoverage.Of(members, [members, organization, everything]).MembershipIds
            .Should().BeEquivalentTo([members.Id, organization.Id],
                "a membership whose role holds * yields no authority through it");
        PermissionCoverage.Of(Stored("users:read"), [everything]).MembershipIds
            .Should().BeEmpty("a membership grants nothing on the platform");
    }
}
