using System.Data;
using System.Text.RegularExpressions;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.Persistence;
using Auth_API.Common.HealthChecks;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;

namespace Auth_API.Tests.Authentication.DelegationConsents;

/// <summary>
/// OI-293 P5 (C5, C8): the consents' SQL as the repository sends it, the consent page's list of
/// targets, the table, its place in the database project and in <c>/ready</c>, and the
/// registrations no test host resolves. The recording connection controls only what comes back;
/// the statements and parameters are Dapper's own.
/// </summary>
public class DelegationConsentPersistenceTests
{
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();

    private static string Collapse(string sql) => Regex.Replace(sql, @"\s+", " ").Trim();

    private static RedirectOrigin Origin(string redirectUri)
    {
        RedirectOrigin.TryFrom(redirectUri, out var origin).Should().BeTrue();
        return origin!;
    }

    // --- the repository ---

    [Fact]
    public async Task TryAdd_InsertsOnlyWhileAbsent_UnderAnUpdateRangeLock_WithTheTimeAsDateTime2()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var at = new DateTime(2026, 12, 5, 10, 0, 0, 123, DateTimeKind.Utc).AddTicks(4567);
        var consent = DelegationConsent.Create(User, Actor, Origin("https://chat.example.com/cb"), at).Value;

        var added = await new DelegationConsentRepository(db).TryAddAsync(consent, CancellationToken.None);

        added.Should().BeTrue();
        var command = db.LastCommand!;
        command.Parameters["UserId"].Should().Be(User);
        command.Parameters["ApplicationId"].Should().Be(Actor);
        command.Parameters["RedirectOrigin"].Should().Be("https://chat.example.com");
        command.Parameters["GrantedAt"].Should().Be(consent.GrantedAt);
        command.ParameterTypes["GrantedAt"].Should().Be(DbType.DateTime2, "Dapper's default DATETIME rounds to about 3 ms");
        var sql = Collapse(command.CommandText);
        sql.Should().Contain(
            "INSERT INTO [dbo].[DelegationConsents] ([UserId], [ApplicationId], [RedirectOrigin], [GrantedAt]) SELECT @UserId, @ApplicationId, @RedirectOrigin, @GrantedAt");
        sql.Should().Contain(
            "WHERE NOT EXISTS ( SELECT 1 FROM [dbo].[DelegationConsents] WITH (UPDLOCK, HOLDLOCK) WHERE [UserId] = @UserId AND [ApplicationId] = @ApplicationId AND [RedirectOrigin] = @RedirectOrigin)");
    }

    [Fact]
    public async Task TryAdd_OfAnAgreementAlreadyKept_WritesNothing_AndSaysSo()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0);
        var consent = DelegationConsent.Create(User, Actor, Origin("https://chat.example.com/cb"), DateTime.UtcNow).Value;

        (await new DelegationConsentRepository(db).TryAddAsync(consent, CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task TryAdd_ThatLosesTheRaceToTheKey_SaysNothingWasWritten()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1, throwOn: _ => SqlExceptions.WithNumber(2627));
        var consent = DelegationConsent.Create(User, Actor, Origin("https://chat.example.com/cb"), DateTime.UtcNow).Value;

        (await new DelegationConsentRepository(db).TryAddAsync(consent, CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task Exists_AsksForThePersonTheApplicationAndExactlyThisOrigin()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        var exists = await new DelegationConsentRepository(db)
            .ExistsAsync(User, Actor, Origin("https://Chat.Example.com:443/cb"), CancellationToken.None);

        exists.Should().BeTrue();
        db.LastCommand!.Parameters["UserId"].Should().Be(User);
        db.LastCommand.Parameters["ApplicationId"].Should().Be(Actor);
        db.LastCommand.Parameters["RedirectOrigin"].Should().Be("https://chat.example.com");
        Collapse(db.LastCommand.CommandText).Should().Contain(
            "WHERE [UserId] = @UserId AND [ApplicationId] = @ApplicationId AND [RedirectOrigin] = @RedirectOrigin");
    }

    [Fact]
    public async Task ExistsForAnyOrigin_AsksForThePersonAndTheApplicationOnly()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0);

        var exists = await new DelegationConsentRepository(db).ExistsForAnyOriginAsync(User, Actor, CancellationToken.None);

        exists.Should().BeFalse();
        db.LastCommand!.Parameters.Keys.Should().BeEquivalentTo(["UserId", "ApplicationId"]);
        var sql = Collapse(db.LastCommand.CommandText);
        sql.Should().Contain("WHERE [UserId] = @UserId AND [ApplicationId] = @ApplicationId)");
        sql.Should().NotContain("RedirectOrigin");
    }

    // --- the consent page's list of targets (C4) ---

    [Fact]
    public void ListTargetsForUser_ComposesTheOneAccessRule_NeverACopy()
    {
        ApplicationDelegationGrantRepository.ListTargetsForUser.Should().Contain(ApplicationAccessRepository.EntitlementPredicateSql);
        Regex.Matches(ApplicationDelegationGrantRepository.ListTargetsForUser, @"\[ApplicationUserAccess\]").Count.Should().Be(1,
            "the invitation lookup comes in once, inside the shared rule");
    }

    [Fact]
    public void ListTargetsForUser_ListsOnlyTargetsOpenToTheActor_OtherThanItself_WithoutAReauthenticationWindow()
    {
        var sql = Collapse(ApplicationDelegationGrantRepository.ListTargetsForUser);

        sql.Should().Contain("FROM [dbo].[ApplicationDelegationGrants] g INNER JOIN [dbo].[Applications] a ON a.[Id] = g.[TargetApplicationId]");
        sql.Should().Contain("WHERE g.[ActorApplicationId] = @ActorApplicationId AND a.[Id] <> @ActorApplicationId AND a.[ReauthenticationMaxAgeMinutes] IS NULL AND");
        sql.Should().Contain("a.[IsDeleted] = 0 AND a.[IsActive] = 1", "the shared rule: active and not deleted");
        sql.Should().EndWith("ORDER BY a.[Name], a.[Id]");
    }

    [Fact]
    public async Task ListTargetsForUser_SendsTheActorThePersonAndTheOpenAccessMode()
    {
        var target = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 0, rowFor: _ => new
        {
            ApplicationId = target, Code = "CRM", Name = "Customers"
        });

        var rows = await new ApplicationDelegationGrantRepository(db).ListTargetsForUserAsync(Actor, User, CancellationToken.None);

        db.LastCommand!.Parameters["ActorApplicationId"].Should().Be(Actor);
        db.LastCommand.Parameters["UserId"].Should().Be(User);
        db.LastCommand.Parameters["Everyone"].Should().Be((byte)ApplicationAccessMode.Everyone);
        rows.Should().ContainSingle().Which.Should().Be(new Auth.Domain.ReadModels.Access.DelegationTargetRow
        {
            ApplicationId = target, Code = "CRM", Name = "Customers"
        });
    }

    // --- the table (C8) ---

    private static string TableSql() =>
        Collapse(string.Join('\n', File.ReadAllText(Path.Combine(
                ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Tables", "Security", "DelegationConsents.sql"))
            .Split('\n')
            .Select(OrganizationCreationSchemaTests.StripLineComment)));

    [Fact]
    public void TheTable_HasItsFourColumns_TheThreeColumnKey_AndTwoNamedForeignKeys()
    {
        var sql = TableSql();

        sql.Should().Contain("CREATE TABLE [dbo].[DelegationConsents]");
        sql.Should().Contain("[UserId] UNIQUEIDENTIFIER NOT NULL");
        sql.Should().Contain("[ApplicationId] UNIQUEIDENTIFIER NOT NULL");
        sql.Should().Contain("[RedirectOrigin] NVARCHAR(300) COLLATE Latin1_General_100_BIN2 NOT NULL",
            "the column RedirectOrigin.MaxLength names, compared byte for byte");
        sql.Should().Contain("[GrantedAt] DATETIME2 NOT NULL");
        sql.Should().Contain("CONSTRAINT [PK_DelegationConsents] PRIMARY KEY CLUSTERED ([UserId], [ApplicationId], [RedirectOrigin])",
            "the key leads with the person: the purge, the user foreign key and the exchange's lookup seek its prefix");
        sql.Should().Contain("CONSTRAINT [FK_DelegationConsents_Users] FOREIGN KEY ([UserId]) REFERENCES [dbo].[Users]([Id])");
        sql.Should().Contain("CONSTRAINT [FK_DelegationConsents_Applications] FOREIGN KEY ([ApplicationId]) REFERENCES [dbo].[Applications]([Id])");
        Regex.Matches(sql, "FOREIGN KEY").Count.Should().Be(2);
        sql.Should().NotContain("CASCADE");
        sql.Should().NotContain("DEFAULT", "every constraint is named, and there is no default to name");
        sql.Should().NotContain("INDEX", "the key's prefix serves every lookup");
        RedirectOrigin.MaxLength.Should().Be(300);
    }

    [Fact]
    public void TheTable_IsInTheDatabaseProject()
    {
        var project = File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_DB", "Auth_DB.sqlproj"));

        project.Should().Contain(@"<Build Include=""dbo\Tables\Security\DelegationConsents.sql"" />");
    }

    [Fact]
    public void Readiness_NamesTheTable()
    {
        DatabaseReadinessHealthCheck.SchemaExpectations.Should().ContainSingle(expectation =>
            expectation.Sql.Contains("OBJECT_ID('dbo.DelegationConsents', 'U') IS NOT NULL")
            && expectation.Name == "DelegationConsents table",
            "every sign-in to an application that acts for its users reads it, so an API ahead of its DACPAC fails them with 'Invalid object name'");
    }

    // --- the registrations (no test host resolves them) ---

    private static string ProgramSource() =>
        File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_API", "Program.cs"));

    [Theory]
    [InlineData(@"AddScoped<IDelegationConsentRepository, DelegationConsentRepository>\(\)")]
    [InlineData(@"AddScoped<Auth\.Application\.Features\.Authentication\.DelegationConsents\.DelegationConsentCheck>\(\)")]
    [InlineData(@"AddScoped<Auth\.Application\.Features\.Authentication\.Authorize\.PendingAuthorizationSignIn>\(\)")]
    [InlineData(@"AddScoped<Auth\.Application\.Features\.Authentication\.DelegationConsents\.DelegationConsentPage>\(\)")]
    public void WhatAuthorizeThePageAndTheExchangeTake_IsRegisteredOnce_PerRequest(string registration)
    {
        Regex.Matches(ProgramSource(), registration).Count.Should().Be(1,
            "a missing registration shows at no startup: every sign-in, or every exchange, then fails with 500");
    }
}
