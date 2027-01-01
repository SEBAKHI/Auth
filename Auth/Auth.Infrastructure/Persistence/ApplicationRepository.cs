using System.Data;
using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Access;
using Dapper;
using AppEntity = Auth.Domain.Entities.Application;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of the application repository.
/// </summary>
public class ApplicationRepository : IApplicationRepository
{
    private readonly IDbConnectionFactory _connectionFactory;

    public ApplicationRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task<AppEntity?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var dto = await connection.QueryFirstOrDefaultAsync<ApplicationDto>(@"
            SELECT
                [Id], [Code], [Name], [Description], [BaseUrl], [LogoUrl], [ContactEmail],
                [IsActive], [AllowSelfRegistration], [RequireTwoFactor], [RequireEmailVerification],
                [SessionTimeoutMinutes], [MaxConcurrentSessions], [ReauthenticationMaxAgeMinutes], [AccessMode], [AllowedScopes], [AllowOrganizationCreation], [OrganizationCreatorRoleId], [DefaultMemberRoleId], [LogoUrlDark], [InitiateLoginUri], [AllowMachineOrganizationsRead], [Theme], [ThemeEnabled], [LogoHeightPx], [BackchannelLogoutUri], [ResourceUri], [LoginPanelShown], [LoginPlatformLogoShown], [FaviconUrl],
                [CreatedAt], [CreatedBy], [ModifiedAt], [ModifiedBy]
            FROM [dbo].[Applications]
            WHERE [Id] = @Id AND [IsDeleted] = 0",
            new { Id = id });

        var entity = dto?.ToEntity();
        if (entity is not null)
        {
            await LoadAllowlistsAsync(connection, entity);
        }

        return entity;
    }

    /// <inheritdoc />
    public async Task<Auth.Domain.ReadModels.Authentication.BackchannelLogoutRegistration?> GetBackchannelLogoutRegistrationAsync(
        Guid id, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        return await connection.QueryFirstOrDefaultAsync<Auth.Domain.ReadModels.Authentication.BackchannelLogoutRegistration>(
            new CommandDefinition(@"
                SELECT [Id] AS [ApplicationId], [Code], [IsActive], [BackchannelLogoutUri]
                FROM [dbo].[Applications]
                WHERE [Id] = @Id AND [IsDeleted] = 0",
                new { Id = id },
                cancellationToken: cancellationToken));
    }

    /// <inheritdoc />
    public async Task<AppEntity?> GetByIdIncludingDeletedAsync(Guid id, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Historical name resolution only (audit views). No redirect-URI
        // hydration and no IsDeleted filter.
        var dto = await connection.QueryFirstOrDefaultAsync<ApplicationDto>(@"
            SELECT
                [Id], [Code], [Name], [Description], [BaseUrl], [LogoUrl], [ContactEmail],
                [IsActive], [AllowSelfRegistration], [RequireTwoFactor], [RequireEmailVerification],
                [SessionTimeoutMinutes], [MaxConcurrentSessions], [ReauthenticationMaxAgeMinutes], [AccessMode], [AllowedScopes], [AllowOrganizationCreation], [OrganizationCreatorRoleId], [DefaultMemberRoleId], [LogoUrlDark], [InitiateLoginUri], [AllowMachineOrganizationsRead], [Theme], [ThemeEnabled], [LogoHeightPx], [BackchannelLogoutUri], [ResourceUri], [LoginPanelShown], [LoginPlatformLogoShown], [FaviconUrl],
                [CreatedAt], [CreatedBy], [ModifiedAt], [ModifiedBy],
                [IsDeleted], [DeletedAt], [DeletedBy]
            FROM [dbo].[Applications]
            WHERE [Id] = @Id",
            new { Id = id });

        return dto?.ToEntity();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AppEntity>> GetByIdsIncludingDeletedAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken)
    {
        var distinct = ids.Distinct().ToArray();
        if (distinct.Length == 0)
        {
            return [];
        }

        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // The same columns as GetByIdIncludingDeletedAsync: names and deleted state
        // for a list, so no redirect-URI hydration and no IsDeleted filter.
        var dtos = await connection.QueryAsync<ApplicationDto>(new CommandDefinition(@"
            SELECT
                [Id], [Code], [Name], [Description], [BaseUrl], [LogoUrl], [ContactEmail],
                [IsActive], [AllowSelfRegistration], [RequireTwoFactor], [RequireEmailVerification],
                [SessionTimeoutMinutes], [MaxConcurrentSessions], [ReauthenticationMaxAgeMinutes], [AccessMode], [AllowedScopes], [AllowOrganizationCreation], [OrganizationCreatorRoleId], [DefaultMemberRoleId], [LogoUrlDark], [InitiateLoginUri], [AllowMachineOrganizationsRead], [Theme], [ThemeEnabled], [LogoHeightPx], [BackchannelLogoutUri], [ResourceUri], [LoginPanelShown], [LoginPlatformLogoShown], [FaviconUrl],
                [CreatedAt], [CreatedBy], [ModifiedAt], [ModifiedBy],
                [IsDeleted], [DeletedAt], [DeletedBy]
            FROM [dbo].[Applications]
            WHERE [Id] IN @Ids",
            new { Ids = distinct },
            cancellationToken: cancellationToken));

        return dtos.Select(dto => dto.ToEntity()).ToList();
    }

    /// <inheritdoc />
    public async Task<AppEntity?> GetByCodeAsync(string code, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var dto = await connection.QueryFirstOrDefaultAsync<ApplicationDto>(@"
            SELECT
                [Id], [Code], [Name], [Description], [BaseUrl], [LogoUrl], [ContactEmail],
                [IsActive], [AllowSelfRegistration], [RequireTwoFactor], [RequireEmailVerification],
                [SessionTimeoutMinutes], [MaxConcurrentSessions], [ReauthenticationMaxAgeMinutes], [AccessMode], [AllowedScopes], [AllowOrganizationCreation], [OrganizationCreatorRoleId], [DefaultMemberRoleId], [LogoUrlDark], [InitiateLoginUri], [AllowMachineOrganizationsRead], [Theme], [ThemeEnabled], [LogoHeightPx], [BackchannelLogoutUri], [ResourceUri], [LoginPanelShown], [LoginPlatformLogoShown], [FaviconUrl],
                [CreatedAt], [CreatedBy], [ModifiedAt], [ModifiedBy]
            FROM [dbo].[Applications]
            WHERE [Code] = @Code AND [IsDeleted] = 0",
            new { Code = code.ToUpperInvariant() });

        var entity = dto?.ToEntity();
        if (entity is not null)
        {
            await LoadAllowlistsAsync(connection, entity);
        }

        return entity;
    }

    // An application's three address allowlists (public sign-in, server-side
    // sign-in, sign-out returns) are persisted the same way, so one set of
    // helpers serves all three. The table name always comes from these
    // constants, never from input.
    private const string RedirectUrisTable = "[dbo].[ApplicationRedirectUris]";
    private const string PostLogoutRedirectUrisTable = "[dbo].[ApplicationPostLogoutRedirectUris]";
    private const string ConfidentialRedirectUrisTable = "[dbo].[ApplicationConfidentialRedirectUris]";

    private static async Task LoadAllowlistsAsync(IDbConnection connection, AppEntity application)
    {
        application.LoadRedirectUris(
            await LoadAllowlistAsync(connection, RedirectUrisTable, application.Id));
        application.LoadPostLogoutRedirectUris(
            await LoadAllowlistAsync(connection, PostLogoutRedirectUrisTable, application.Id));
        application.LoadConfidentialRedirectUris(
            await LoadAllowlistAsync(connection, ConfidentialRedirectUrisTable, application.Id));
    }

    private static Task<IEnumerable<string>> LoadAllowlistAsync(
        IDbConnection connection, string table, Guid applicationId) =>
        connection.QueryAsync<string>($@"
            SELECT [Uri]
            FROM {table}
            WHERE [ApplicationId] = @ApplicationId
            ORDER BY [CreatedAt]",
            new { ApplicationId = applicationId });

    /// <summary>Writes an allowlist's rows, in the caller's transaction; none for an empty list.</summary>
    private static async Task InsertAllowlistAsync(
        IDbConnection connection,
        IDbTransaction transaction,
        string table,
        Guid applicationId,
        IReadOnlyList<string> uris,
        Guid createdBy)
    {
        if (uris.Count == 0)
        {
            return;
        }

        await connection.ExecuteAsync($@"
                INSERT INTO {table} ([ApplicationId], [Uri], [CreatedBy])
                VALUES (@ApplicationId, @Uri, @CreatedBy)",
            uris.Select(uri => new
            {
                ApplicationId = applicationId,
                Uri = uri,
                CreatedBy = createdBy
            }),
            transaction);
    }

    /// <summary>
    /// Replaces an allowlist (delete, then reinsert; each list is capped at 20
    /// entries, so this stays trivial), both in the caller's transaction: a failed
    /// reinsert must never leave the application with an emptied list.
    /// </summary>
    private static async Task ReplaceAllowlistAsync(
        IDbConnection connection,
        IDbTransaction transaction,
        string table,
        Guid applicationId,
        IReadOnlyList<string> uris,
        Guid createdBy)
    {
        await connection.ExecuteAsync($@"
            DELETE FROM {table}
            WHERE [ApplicationId] = @ApplicationId",
            new { ApplicationId = applicationId },
            transaction);

        await InsertAllowlistAsync(connection, transaction, table, applicationId, uris, createdBy);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AppEntity>> GetAllAsync(CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var dtos = await connection.QueryAsync<ApplicationDto>(@"
            SELECT
                [Id], [Code], [Name], [Description], [BaseUrl], [LogoUrl], [ContactEmail],
                [IsActive], [AllowSelfRegistration], [RequireTwoFactor], [RequireEmailVerification],
                [SessionTimeoutMinutes], [MaxConcurrentSessions], [ReauthenticationMaxAgeMinutes], [AccessMode], [AllowedScopes], [AllowOrganizationCreation], [OrganizationCreatorRoleId], [DefaultMemberRoleId], [LogoUrlDark], [InitiateLoginUri], [AllowMachineOrganizationsRead], [Theme], [ThemeEnabled], [LogoHeightPx], [BackchannelLogoutUri], [ResourceUri], [LoginPanelShown], [LoginPlatformLogoShown], [FaviconUrl],
                [CreatedAt], [CreatedBy], [ModifiedAt], [ModifiedBy]
            FROM [dbo].[Applications]
            WHERE [IsDeleted] = 0
            ORDER BY [Code]");

        return dtos.Select(dto => dto.ToEntity()).ToList().AsReadOnly();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AppEntity>> GetActiveAsync(CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var dtos = await connection.QueryAsync<ApplicationDto>(@"
            SELECT
                [Id], [Code], [Name], [Description], [BaseUrl], [LogoUrl], [ContactEmail],
                [IsActive], [AllowSelfRegistration], [RequireTwoFactor], [RequireEmailVerification],
                [SessionTimeoutMinutes], [MaxConcurrentSessions], [ReauthenticationMaxAgeMinutes], [AccessMode], [AllowedScopes], [AllowOrganizationCreation], [OrganizationCreatorRoleId], [DefaultMemberRoleId], [LogoUrlDark], [InitiateLoginUri], [AllowMachineOrganizationsRead], [Theme], [ThemeEnabled], [LogoHeightPx], [BackchannelLogoutUri], [ResourceUri], [LoginPanelShown], [LoginPlatformLogoShown], [FaviconUrl],
                [CreatedAt], [CreatedBy], [ModifiedAt], [ModifiedBy]
            FROM [dbo].[Applications]
            WHERE [IsActive] = 1 AND [IsDeleted] = 0
            ORDER BY [Code]");

        return dtos.Select(dto => dto.ToEntity()).ToList().AsReadOnly();
    }

    /// <inheritdoc />
    public async Task<bool> ExistsByCodeAsync(string code, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Deliberately includes soft-deleted rows: a deleted application's
        // code stays reserved and can never be claimed by a new application.
        var count = await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1) FROM [dbo].[Applications]
            WHERE [Code] = @Code",
            new { Code = code.ToUpperInvariant() });

        return count > 0;
    }

    /// <summary>
    /// The resource-address check (OI-293 P1): served by <c>UX_Applications_ResourceUri</c>, and
    /// compared under the column's collation, as that index compares.
    /// </summary>
    internal const string IsResourceUriInUseSql = @"
            SELECT CASE WHEN EXISTS (
                SELECT 1 FROM [dbo].[Applications]
                WHERE [ResourceUri] = @ResourceUri
                  AND (@ExceptApplicationId IS NULL OR [Id] <> @ExceptApplicationId)
            ) THEN 1 ELSE 0 END";

    /// <inheritdoc />
    public async Task<bool> IsResourceUriInUseAsync(
        string resourceUri, Guid? exceptApplicationId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Soft-deleted rows included, as for the code: the index covers them.
        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            IsResourceUriInUseSql,
            new { ResourceUri = resourceUri, ExceptApplicationId = exceptApplicationId },
            cancellationToken: cancellationToken));
    }

    /// <inheritdoc />
    public async Task<AppEntity> CreateAsync(AppEntity application, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        // Every configurable column is written here: a value the caller set and
        // the INSERT silently dropped would come back from the next read as the
        // column default, with nothing to show the setting was lost.
        await connection.ExecuteAsync(@"
            INSERT INTO [dbo].[Applications] (
                [Id], [Code], [Name], [Description], [BaseUrl], [LogoUrl], [ContactEmail],
                [IsActive], [AllowSelfRegistration], [RequireTwoFactor], [RequireEmailVerification],
                [SessionTimeoutMinutes], [MaxConcurrentSessions], [ReauthenticationMaxAgeMinutes], [AccessMode], [AllowedScopes], [AllowOrganizationCreation], [OrganizationCreatorRoleId], [DefaultMemberRoleId], [LogoUrlDark], [InitiateLoginUri], [AllowMachineOrganizationsRead], [Theme], [ThemeEnabled], [LogoHeightPx], [BackchannelLogoutUri], [ResourceUri], [LoginPanelShown], [LoginPlatformLogoShown], [FaviconUrl],
                [CreatedAt], [CreatedBy], [ModifiedAt], [ModifiedBy]
            ) VALUES (
                @Id, @Code, @Name, @Description, @BaseUrl, @LogoUrl, @ContactEmail,
                @IsActive, @AllowSelfRegistration, @RequireTwoFactor, @RequireEmailVerification,
                @SessionTimeoutMinutes, @MaxConcurrentSessions, @ReauthenticationMaxAgeMinutes, @AccessMode, @AllowedScopes, @AllowOrganizationCreation, @OrganizationCreatorRoleId, @DefaultMemberRoleId, @LogoUrlDark, @InitiateLoginUri, @AllowMachineOrganizationsRead, @Theme, @ThemeEnabled, @LogoHeightPx, @BackchannelLogoutUri, @ResourceUri, @LoginPanelShown, @LoginPlatformLogoShown, @FaviconUrl,
                @CreatedAt, @CreatedBy, @ModifiedAt, @ModifiedBy
            )",
            new
            {
                application.Id,
                application.Code,
                application.Name,
                application.Description,
                application.BaseUrl,
                application.LogoUrl,
                application.LogoUrlDark,
                application.InitiateLoginUri,
                application.BackchannelLogoutUri,
                application.ResourceUri,
                application.ContactEmail,
                application.IsActive,
                application.AllowSelfRegistration,
                application.RequireTwoFactor,
                application.RequireEmailVerification,
                application.SessionTimeoutMinutes,
                application.MaxConcurrentSessions,
                application.ReauthenticationMaxAgeMinutes,
                AccessMode = (byte)application.AccessMode,
                AllowedScopes = application.AllowedScopes.OptionalValue,
                application.AllowOrganizationCreation,
                application.OrganizationCreatorRoleId,
                application.DefaultMemberRoleId,
                application.AllowMachineOrganizationsRead,
                Theme = ThemeJsonOf(application),
                application.ThemeEnabled,
                LogoHeightPx = application.LogoHeight?.Px,
                application.LoginPanelShown,
                application.LoginPlatformLogoShown,
                application.FaviconUrl,
                application.CreatedAt,
                application.CreatedBy,
                application.ModifiedAt,
                application.ModifiedBy
            },
            transaction);

        // The allowlists are part of the application, so they land in the same
        // transaction: never an application row whose allowlist is a partial write.
        await InsertAllowlistAsync(
            connection, transaction, RedirectUrisTable, application.Id, application.RedirectUris, application.CreatedBy);
        await InsertAllowlistAsync(
            connection, transaction, PostLogoutRedirectUrisTable, application.Id, application.PostLogoutRedirectUris, application.CreatedBy);
        await InsertAllowlistAsync(
            connection, transaction, ConfidentialRedirectUrisTable, application.Id, application.ConfidentialRedirectUris, application.CreatedBy);

        transaction.Commit();

        return application;
    }

    /// <inheritdoc />
    public async Task UpdateAsync(AppEntity application, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        await connection.ExecuteAsync(@"
            UPDATE [dbo].[Applications] SET
                [Name] = @Name,
                [Description] = @Description,
                [BaseUrl] = @BaseUrl,
                [LogoUrl] = @LogoUrl,
                [LogoUrlDark] = @LogoUrlDark,
                [FaviconUrl] = @FaviconUrl,
                [InitiateLoginUri] = @InitiateLoginUri,
                [BackchannelLogoutUri] = @BackchannelLogoutUri,
                [ResourceUri] = @ResourceUri,
                [ContactEmail] = @ContactEmail,
                [IsActive] = @IsActive,
                [AllowSelfRegistration] = @AllowSelfRegistration,
                [RequireTwoFactor] = @RequireTwoFactor,
                [RequireEmailVerification] = @RequireEmailVerification,
                [SessionTimeoutMinutes] = @SessionTimeoutMinutes,
                [MaxConcurrentSessions] = @MaxConcurrentSessions,
                [ReauthenticationMaxAgeMinutes] = @ReauthenticationMaxAgeMinutes,
                [AccessMode] = @AccessMode,
                [AllowedScopes] = @AllowedScopes,
                [AllowOrganizationCreation] = @AllowOrganizationCreation,
                [OrganizationCreatorRoleId] = @OrganizationCreatorRoleId,
                [DefaultMemberRoleId] = @DefaultMemberRoleId,
                [ModifiedAt] = @ModifiedAt,
                [ModifiedBy] = @ModifiedBy
            WHERE [Id] = @Id",
            new
            {
                application.Id,
                application.Name,
                application.Description,
                application.BaseUrl,
                application.LogoUrl,
                application.LogoUrlDark,
                application.FaviconUrl,
                application.InitiateLoginUri,
                application.BackchannelLogoutUri,
                application.ResourceUri,
                application.ContactEmail,
                application.IsActive,
                application.AllowSelfRegistration,
                application.RequireTwoFactor,
                application.RequireEmailVerification,
                application.SessionTimeoutMinutes,
                application.MaxConcurrentSessions,
                application.ReauthenticationMaxAgeMinutes,
                AccessMode = (byte)application.AccessMode,
                AllowedScopes = application.AllowedScopes.OptionalValue,
                application.AllowOrganizationCreation,
                application.OrganizationCreatorRoleId,
                application.DefaultMemberRoleId,
                application.ModifiedAt,
                application.ModifiedBy
            },
            transaction);

        // Sync the three allowlists inside the update's transaction. An emptied
        // sign-in list would break every authorization request for the
        // application, an emptied sign-out list every return its relying party
        // relies on.
        var writtenBy = application.ModifiedBy ?? application.CreatedBy;
        await ReplaceAllowlistAsync(
            connection, transaction, RedirectUrisTable, application.Id, application.RedirectUris, writtenBy);
        await ReplaceAllowlistAsync(
            connection, transaction, PostLogoutRedirectUrisTable, application.Id, application.PostLogoutRedirectUris, writtenBy);
        await ReplaceAllowlistAsync(
            connection, transaction, ConfidentialRedirectUrisTable, application.Id, application.ConfidentialRedirectUris, writtenBy);

        transaction.Commit();
    }

    /// <inheritdoc />
    public async Task<bool> UpdateMachineOrganizationsReadAsync(AppEntity application, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Its own statement, never part of UpdateAsync: a settings save built from an older copy
        // of the application cannot switch the consent back. Conditional on the stored value
        // differing: of two administrators switching it from stale copies, one writes and the
        // other learns nothing changed, so the change is audited once.
        var affected = await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE [dbo].[Applications] SET
                [AllowMachineOrganizationsRead] = @AllowMachineOrganizationsRead,
                [ModifiedAt] = @ModifiedAt,
                [ModifiedBy] = @ModifiedBy
            WHERE [Id] = @Id AND [IsDeleted] = 0
              AND [AllowMachineOrganizationsRead] <> @AllowMachineOrganizationsRead",
            new
            {
                application.Id,
                application.AllowMachineOrganizationsRead,
                application.ModifiedAt,
                application.ModifiedBy
            },
            cancellationToken: cancellationToken));

        return affected == 1;
    }

    /// <inheritdoc />
    public async Task<bool> UpdateAppearanceAsync(AppEntity application, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Its own statement, never part of UpdateAsync, for the reason given at
        // UpdateMachineOrganizationsReadAsync: a settings save built from an older copy of the
        // application cannot put back an appearance switched off or replaced since.
        var affected = await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE [dbo].[Applications] SET
                [Theme] = @Theme,
                [ThemeEnabled] = @ThemeEnabled,
                [ModifiedAt] = @ModifiedAt,
                [ModifiedBy] = @ModifiedBy
            WHERE [Id] = @Id AND [IsDeleted] = 0",
            new
            {
                application.Id,
                Theme = ThemeJsonOf(application),
                application.ThemeEnabled,
                application.ModifiedAt,
                application.ModifiedBy
            },
            cancellationToken: cancellationToken));

        return affected == 1;
    }

    /// <inheritdoc />
    public async Task<bool> UpdateLogoHeightAsync(AppEntity application, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Its own statement, never part of UpdateAsync, for the reason given at
        // UpdateMachineOrganizationsReadAsync.
        var affected = await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE [dbo].[Applications] SET
                [LogoHeightPx] = @LogoHeightPx,
                [ModifiedAt] = @ModifiedAt,
                [ModifiedBy] = @ModifiedBy
            WHERE [Id] = @Id AND [IsDeleted] = 0",
            new
            {
                application.Id,
                LogoHeightPx = application.LogoHeight?.Px,
                application.ModifiedAt,
                application.ModifiedBy
            },
            cancellationToken: cancellationToken));

        return affected == 1;
    }

    /// <inheritdoc />
    public async Task<bool> UpdateLoginPanelAsync(AppEntity application, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Its own statement, never part of UpdateAsync, for the reason given at
        // UpdateMachineOrganizationsReadAsync.
        var affected = await connection.ExecuteAsync(new CommandDefinition(@"
            UPDATE [dbo].[Applications] SET
                [LoginPanelShown] = @LoginPanelShown,
                [LoginPlatformLogoShown] = @LoginPlatformLogoShown,
                [ModifiedAt] = @ModifiedAt,
                [ModifiedBy] = @ModifiedBy
            WHERE [Id] = @Id AND [IsDeleted] = 0",
            new
            {
                application.Id,
                application.LoginPanelShown,
                application.LoginPlatformLogoShown,
                application.ModifiedAt,
                application.ModifiedBy
            },
            cancellationToken: cancellationToken));

        return affected == 1;
    }

    // An application's appearance is always written in full, the shipped preset
    // included: its NULL means "none saved", not "the preset".
    private static string? ThemeJsonOf(AppEntity application) =>
        application.Theme is null ? null : PlatformSettingsRepository.ThemeJson.Serialize(application.Theme, application.ThemeOwnChoices);

    /// <inheritdoc />
    public async Task DeleteAsync(Guid id, Guid deletedBy, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        // The application's lock before anything else: its machine keys are revoked below.
        await NamedLock.TakeAsync(connection, transaction, NamedLock.OfOwner(id), cancellationToken);

        // Soft delete: the row stays (child FKs keep their history) but the
        // application is deactivated and its credentials die with it, atomically.
        await connection.ExecuteAsync(@"
            UPDATE [dbo].[Applications]
            SET [IsDeleted] = 1,
                [DeletedAt] = GETUTCDATE(),
                [DeletedBy] = @DeletedBy,
                [IsActive] = 0,
                [ModifiedAt] = GETUTCDATE(),
                [ModifiedBy] = @DeletedBy
            WHERE [Id] = @Id AND [IsDeleted] = 0",
            new { Id = id, DeletedBy = deletedBy },
            transaction);

        // The keys are revoked by the system, not by an administrator: their reason is a code the
        // console names in the reader's language (Q6), not prose frozen in one language.
        var revocation = new { Id = id, DeletedBy = deletedBy, RevokeReason = KeyRevocationReasons.ApplicationDeleted };

        await connection.ExecuteAsync(@"
            UPDATE [dbo].[ApiKeys]
            SET [RevokedAt] = GETUTCDATE(),
                [RevokedBy] = @DeletedBy,
                [RevokeReason] = @RevokeReason
            WHERE [ApplicationId] = @Id AND [RevokedAt] IS NULL",
            revocation,
            transaction);

        await connection.ExecuteAsync(@"
            UPDATE [dbo].[WebhookKeys]
            SET [RevokedAt] = GETUTCDATE(),
                [RevokedBy] = @DeletedBy,
                [RevokeReason] = @RevokeReason
            WHERE [ApplicationId] = @Id AND [RevokedAt] IS NULL",
            revocation,
            transaction);

        // Its machine keys too (OI-128). The token endpoint already refuses a key of a deleted
        // application by its join; revoking them here makes the console say so as well.
        await connection.ExecuteAsync(@"
            UPDATE [dbo].[ApplicationMachineKeys]
            SET [RevokedAt] = GETUTCDATE(),
                [RevokedBy] = @DeletedBy,
                [RevokeReason] = @RevokeReason
            WHERE [ApplicationId] = @Id AND [RevokedAt] IS NULL",
            revocation,
            transaction);

        transaction.Commit();
    }

    private static readonly IReadOnlyDictionary<string, string[]> PagedSortColumns = SortSql.Map(
        (SortFields.Applications.Name, ["[Name]"]),
        (SortFields.Applications.Code, ["[Code]"]),
        (SortFields.Applications.Description, ["[Description]"]),
        (SortFields.Applications.BaseUrl, ["[BaseUrl]"]),
        (SortFields.Applications.ContactEmail, ["[ContactEmail]"]),
        (SortFields.Applications.Status, ["[IsActive]"]),
        (SortFields.Applications.IsActive, ["[IsActive]"]),
        (SortFields.Applications.AllowSelfRegistration, ["[AllowSelfRegistration]"]),
        (SortFields.Applications.RequireTwoFactor, ["[RequireTwoFactor]"]),
        (SortFields.Applications.RequireEmailVerification, ["[RequireEmailVerification]"]),
        (SortFields.Applications.SessionTimeoutMinutes, ["[SessionTimeoutMinutes]"]),
        (SortFields.Applications.MaxConcurrentSessions, ["[MaxConcurrentSessions]"]),
        (SortFields.Applications.CreatedAt, ["[CreatedAt]"]),
        (SortFields.Applications.ModifiedAt, ["[ModifiedAt]"]));

    /// <inheritdoc />
    public async Task<(IReadOnlyList<AppEntity> Applications, int TotalCount)> GetPagedAsync(
        int pageNumber,
        int pageSize,
        string? search,
        bool? isActive,
        string? sortBy,
        SortDirection sortDirection,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var whereClause = "WHERE [IsDeleted] = 0";
        if (!string.IsNullOrWhiteSpace(search))
        {
            whereClause += " AND ([Code] LIKE @Search OR [Name] LIKE @Search OR [Description] LIKE @Search)";
        }
        if (isActive.HasValue)
        {
            whereClause += " AND [IsActive] = @IsActive";
        }

        var countSql = $"SELECT COUNT(1) FROM [dbo].[Applications] {whereClause}";
        var totalCount = await connection.ExecuteScalarAsync<int>(countSql, new
        {
            Search = $"%{search}%",
            IsActive = isActive
        });

        var offset = (pageNumber - 1) * pageSize;
        var orderBy = SortSql.OrderBy(
            PagedSortColumns, sortBy, sortDirection, "[Code]", "[Id]");
        var dataSql = $@"
            SELECT
                [Id], [Code], [Name], [Description], [BaseUrl], [LogoUrl], [ContactEmail],
                [IsActive], [AllowSelfRegistration], [RequireTwoFactor], [RequireEmailVerification],
                [SessionTimeoutMinutes], [MaxConcurrentSessions], [ReauthenticationMaxAgeMinutes], [AccessMode], [AllowedScopes], [AllowOrganizationCreation], [OrganizationCreatorRoleId], [DefaultMemberRoleId], [LogoUrlDark], [InitiateLoginUri], [AllowMachineOrganizationsRead], [Theme], [ThemeEnabled], [LogoHeightPx], [BackchannelLogoutUri], [ResourceUri], [LoginPanelShown], [LoginPlatformLogoShown], [FaviconUrl],
                [CreatedAt], [CreatedBy], [ModifiedAt], [ModifiedBy]
            FROM [dbo].[Applications]
            {whereClause}
            ORDER BY {orderBy}
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY";

        var dtos = await connection.QueryAsync<ApplicationDto>(dataSql, new
        {
            Search = $"%{search}%",
            IsActive = isActive,
            Offset = offset,
            PageSize = pageSize
        });

        var applications = dtos.Select(dto => dto.ToEntity()).ToList().AsReadOnly();
        return (applications, totalCount);
    }

    /// <inheritdoc />
    public async Task<bool> HasActiveUserAssignmentsAsync(Guid applicationId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // The three ways a user is attached to an application, matching
        // GetUsersPagedAsync exactly. They must stay in step: a delete guard
        // that sees fewer attachments than the console's Users tab lets an
        // administrator delete an application that visibly still has users.
        var count = await connection.ExecuteScalarAsync<int>(@"
            SELECT TOP 1 1
            WHERE EXISTS (
                SELECT 1 FROM [dbo].[ApplicationUserAccess] aua
                WHERE aua.[ApplicationId] = @ApplicationId
                  AND aua.[IsActive] = 1
                  AND aua.[RevokedAt] IS NULL
                  AND (aua.[ExpiresAt] IS NULL OR aua.[ExpiresAt] > GETUTCDATE()))
               OR EXISTS (
                SELECT 1 FROM [dbo].[UserRoles] ur
                WHERE ur.[ApplicationId] = @ApplicationId
                  AND ur.[IsActive] = 1
                  AND (ur.[ExpiresAt] IS NULL OR ur.[ExpiresAt] > GETUTCDATE()))
               OR EXISTS (
                SELECT 1 FROM [dbo].[OrganizationUserRoles] our
                WHERE our.[ApplicationId] = @ApplicationId
                  AND our.[IsActive] = 1
                  AND (our.[ExpiresAt] IS NULL OR our.[ExpiresAt] > GETUTCDATE()))",
            new { ApplicationId = applicationId });

        return count > 0;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AvailableApplicationRow>> GetAvailableForOrganizationAsync(
        Guid organizationId,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Restricted applications are filtered out at the source rather than
        // hidden in the console: an organization can never enable one, because a
        // restricted application admits only the users on its own access list.
        // Already-enabled applications are excluded too, so the picker offers
        // nothing that would come back as a conflict.
        var rows = await connection.QueryAsync<AvailableApplicationRow>(@"
            SELECT a.[Id] AS ApplicationId, a.[Code], a.[Name], a.[LogoUrl], a.[LogoUrlDark]
            FROM [dbo].[Applications] a
            WHERE a.[IsDeleted] = 0
              AND a.[IsActive] = 1
              AND a.[AccessMode] = @Everyone
              AND NOT EXISTS (
                SELECT 1 FROM [dbo].[OrganizationApplications] oa
                WHERE oa.[ApplicationId] = a.[Id]
                  AND oa.[OrganizationId] = @OrganizationId
                  AND oa.[IsActive] = 1)
            ORDER BY a.[Name]",
            new
            {
                OrganizationId = organizationId,
                Everyone = (byte)ApplicationAccessMode.Everyone
            });

        return rows.ToList().AsReadOnly();
    }

    /// <inheritdoc />
    public async Task<bool> HasActiveOrganizationsAsync(Guid applicationId, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var count = await connection.ExecuteScalarAsync<int>(@"
            SELECT COUNT(1) FROM [dbo].[OrganizationApplications]
            WHERE [ApplicationId] = @ApplicationId
              AND [IsActive] = 1
              AND ([ExpiresAt] IS NULL OR [ExpiresAt] > GETUTCDATE())",
            new { ApplicationId = applicationId });

        return count > 0;
    }

    private static readonly IReadOnlyDictionary<string, string[]> RoleSortColumns = SortSql.Map(
        (SortFields.Roles.Name, ["[Name]"]),
        (SortFields.Roles.Code, ["[Code]"]),
        (SortFields.Roles.Description, ["[Description]"]),
        (SortFields.Roles.IsSystem, ["[IsSystem]"]),
        (SortFields.Roles.IsActive, ["[IsActive]"]),
        (SortFields.Roles.CreatedAt, ["[CreatedAt]"]),
        (SortFields.Roles.ModifiedAt, ["[ModifiedAt]"]));

    /// <inheritdoc />
    public async Task<IReadOnlyList<Role>> GetRolesAsync(
        Guid applicationId,
        string? sortBy,
        SortDirection sortDirection,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var orderBy = SortSql.OrderBy(RoleSortColumns, sortBy, sortDirection, "[Code]", "[Id]");
        var roles = await connection.QueryAsync<RoleDto>($@"
            SELECT
                [Id], [ApplicationId], [Code], [Name], [Description],
                [IsSystem], [IsActive],
                [CreatedAt], [CreatedBy], [ModifiedAt], [ModifiedBy]
            FROM [dbo].[Roles]
            WHERE [ApplicationId] = @ApplicationId
            ORDER BY {orderBy}",
            new { ApplicationId = applicationId });

        return roles.Select(r => r.ToEntity()).ToList().AsReadOnly();
    }

    private static readonly IReadOnlyDictionary<string, string[]> PermissionSortColumns = SortSql.Map(
        (SortFields.Permissions.Name, ["[Name]"]),
        (SortFields.Permissions.Code, ["[Code]"]),
        (SortFields.Permissions.Description, ["[Description]"]),
        (SortFields.Permissions.Level, ["[Level]"]),
        (SortFields.Permissions.IsWildcard, ["[IsWildcard]"]),
        (SortFields.Permissions.IsActive, ["[IsActive]"]),
        (SortFields.Permissions.CreatedAt, ["[CreatedAt]"]),
        (SortFields.Permissions.ModifiedAt, ["[ModifiedAt]"]));

    /// <inheritdoc />
    public async Task<IReadOnlyList<Permission>> GetPermissionsAsync(
        Guid applicationId,
        string? sortBy,
        SortDirection sortDirection,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var orderBy = SortSql.OrderBy(PermissionSortColumns, sortBy, sortDirection, "[Code]", "[Id]");
        var permissions = await connection.QueryAsync<PermissionDto>($@"
            SELECT
                [Id], [ApplicationId], [ParentId], [Code], [Name], [Description],
                [Level], [IsWildcard], [IsActive],
                [CreatedAt], [CreatedBy], [ModifiedAt], [ModifiedBy]
            FROM [dbo].[Permissions]
            WHERE [ApplicationId] = @ApplicationId
            ORDER BY {orderBy}",
            new { ApplicationId = applicationId });

        return permissions.Select(p => p.ToEntity()).ToList().AsReadOnly();
    }

    // Internal DTO for mapping from database
    private record ApplicationDto
    {
        public Guid Id { get; init; }
        public string Code { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string? Description { get; init; }
        public string? BaseUrl { get; init; }
        public string? LogoUrl { get; init; }
        public string? LogoUrlDark { get; init; }
        public string? FaviconUrl { get; init; }
        public string? InitiateLoginUri { get; init; }
        public string? BackchannelLogoutUri { get; init; }
        public string? ResourceUri { get; init; }
        public string? ContactEmail { get; init; }
        public bool IsActive { get; init; }
        public bool AllowSelfRegistration { get; init; }
        public bool RequireTwoFactor { get; init; }
        public bool RequireEmailVerification { get; init; }
        public int SessionTimeoutMinutes { get; init; }
        public int MaxConcurrentSessions { get; init; }
        public int? ReauthenticationMaxAgeMinutes { get; init; }
        public ApplicationAccessMode AccessMode { get; init; }
        public string? AllowedScopes { get; init; }
        public bool AllowOrganizationCreation { get; init; }
        public Guid? OrganizationCreatorRoleId { get; init; }
        public Guid? DefaultMemberRoleId { get; init; }

        // False when a SELECT ever leaves the column out: a reader that forgets it withholds the
        // machine directory read instead of granting it.
        public bool AllowMachineOrganizationsRead { get; init; }
        public string? Theme { get; init; }
        public bool ThemeEnabled { get; init; }
        public int? LogoHeightPx { get; init; }

        // True, as the columns' defaults, when a SELECT ever leaves one out.
        public bool LoginPanelShown { get; init; } = true;
        public bool LoginPlatformLogoShown { get; init; } = true;
        public DateTime CreatedAt { get; init; }
        public Guid CreatedBy { get; init; }
        public DateTime? ModifiedAt { get; init; }
        public Guid? ModifiedBy { get; init; }
        public bool IsDeleted { get; init; }
        public DateTime? DeletedAt { get; init; }
        public Guid? DeletedBy { get; init; }

        public AppEntity ToEntity()
        {
            var entity = new AppEntity(
                Id,
                Code,
                Name,
                Description,
                BaseUrl,
                LogoUrl,
                ContactEmail,
                IsActive,
                AllowSelfRegistration,
                RequireTwoFactor,
                RequireEmailVerification,
                SessionTimeoutMinutes,
                MaxConcurrentSessions,
                CreatedAt,
                CreatedBy,
                ModifiedAt,
                ModifiedBy,
                AccessMode);
            entity.LoadReauthenticationMaxAge(ReauthenticationMaxAgeMinutes);
            entity.LoadLogoUrlDark(LogoUrlDark);
            entity.LoadFaviconUrl(FaviconUrl);
            entity.LoadInitiateLoginUri(InitiateLoginUri);
            entity.LoadBackchannelLogoutUri(BackchannelLogoutUri);
            entity.LoadResourceUri(ResourceUri);
            entity.LoadAllowedScopes(AllowedScopes);
            entity.LoadOrganizationCreation(AllowOrganizationCreation, OrganizationCreatorRoleId);
            entity.LoadDefaultMemberRole(DefaultMemberRoleId);
            entity.LoadMachineOrganizationsRead(AllowMachineOrganizationsRead);
            entity.LoadAppearance(
                PlatformSettingsRepository.ThemeJson.ReadOrNull(Theme),
                PlatformSettingsRepository.ThemeJson.ReadOwn(Theme),
                ThemeEnabled);
            entity.LoadLogoHeight(LogoHeightPx);
            entity.LoadLoginPanel(LoginPanelShown, LoginPlatformLogoShown);
            entity.LoadDeletionState(IsDeleted, DeletedAt, DeletedBy);
            return entity;
        }
    }

    private record RoleDto
    {
        public Guid Id { get; init; }
        public Guid? ApplicationId { get; init; }
        public string Code { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string? Description { get; init; }
        public bool IsSystem { get; init; }
        public bool IsActive { get; init; }
        public DateTime CreatedAt { get; init; }
        public Guid CreatedBy { get; init; }
        public DateTime? ModifiedAt { get; init; }
        public Guid? ModifiedBy { get; init; }

        public Role ToEntity() => new(
            Id,
            ApplicationId,
            Code,
            Name,
            Description,
            IsActive,
            IsSystem,
            CreatedAt,
            CreatedBy,
            ModifiedAt,
            ModifiedBy);
    }

    private static readonly IReadOnlyDictionary<string, string[]> ApplicationUserSortColumns = SortSql.Map(
        (SortFields.ApplicationUsers.Email, ["u.[Email]"]),
        (SortFields.ApplicationUsers.FirstName, ["u.[FirstName]", "u.[LastName]"]),
        (SortFields.ApplicationUsers.LastName, ["u.[LastName]", "u.[FirstName]"]),
        (SortFields.ApplicationUsers.DisplayName, ["u.[FullName]"]),
        (SortFields.ApplicationUsers.Status, ["u.[Status]"]),
        (SortFields.ApplicationUsers.LastLoginAt, ["u.[LastLoginUtc]"]),
        (SortFields.ApplicationUsers.CreatedAt, ["u.[CreatedAt]"]));

    /// <inheritdoc />
    public async Task<(IReadOnlyList<ApplicationUserRow> Users, int TotalCount)> GetUsersPagedAsync(
        Guid applicationId,
        int pageNumber,
        int pageSize,
        string? searchTerm,
        string? sortBy,
        SortDirection sortDirection,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var offset = (pageNumber - 1) * pageSize;
        var searchPattern = string.IsNullOrEmpty(searchTerm) ? null : $"%{searchTerm}%";
        var orderBy = SortSql.OrderBy(
            ApplicationUserSortColumns, sortBy, sortDirection, "u.[Email]", "u.[Id]");

        // A user is attached to the application when they are invited on its
        // access list, or hold an active app-scoped role directly (UserRoles) or
        // through an organization (OrganizationUserRoles) — the same three
        // signals as HasActiveUserAssignmentsAsync, which must not drift.
        //
        // Attachment is not admission: an app-scoped role alone does not let
        // anyone into a restricted application (the invitation does), and
        // everyone signs in to an open one without appearing here. The tab is a
        // roster, and the console labels it as one.
        //
        // Each signal is written ONCE and evaluated once per row, through the
        // CROSS APPLY below. It used to be written twice — once to decide who
        // belongs in the list, once again to label each row with how — so the
        // same row was tested up to six times, and worse, the two copies could
        // be edited apart until a user was listed with every label reading
        // "no". One source, one evaluation, no way to disagree.
        //
        // The three live in UserAccessSql, shared with the users page's
        // application filter, which must never miss someone this tab lists.
        var attachmentSources = $@"
                CROSS APPLY (VALUES (
                    CAST(CASE WHEN {UserAccessSql.IsInvitedToApplication("u")}
                        THEN 1 ELSE 0 END AS BIT),
                    CAST(CASE WHEN {UserAccessSql.HoldsApplicationRoleDirectly("u")}
                        THEN 1 ELSE 0 END AS BIT),
                    CAST(CASE WHEN {UserAccessSql.HoldsApplicationRoleThroughOrganization("u")}
                        THEN 1 ELSE 0 END AS BIT)
                )) AS src ([ViaGrant], [ViaDirect], [ViaOrganization])";

        var filter = $@"
            u.[IsDeleted] = 0
              AND {UserSearchSql.Matches("u")}
              AND (src.[ViaGrant] = 1 OR src.[ViaDirect] = 1 OR src.[ViaOrganization] = 1)";

        var sql = $@"
            SELECT COUNT(1)
            FROM [dbo].[Users] u
            {attachmentSources}
            WHERE {filter};

            SELECT
                u.[Id] AS [UserId],
                u.[Email],
                u.[FirstName],
                u.[LastName],
                u.[FullName] AS [DisplayName],
                u.[ProfileImageUrl],
                u.[Status],
                u.[LastLoginUtc] AS [LastLoginAt],
                u.[CreatedAt],
                rn.[RoleNames],
                src.[ViaGrant],
                src.[ViaDirect],
                src.[ViaOrganization]
            FROM [dbo].[Users] u
            {attachmentSources}
            OUTER APPLY (
                SELECT STRING_AGG(x.[Name], ', ') WITHIN GROUP (ORDER BY x.[Name]) AS [RoleNames]
                FROM (
                    SELECT r.[Name]
                    FROM [dbo].[UserRoles] ur
                    INNER JOIN [dbo].[Roles] r ON ur.[RoleId] = r.[Id]
                    WHERE ur.[UserId] = u.[Id]
                      AND ur.[ApplicationId] = @ApplicationId
                      AND ur.[IsActive] = 1
                      AND (ur.[ExpiresAt] IS NULL OR ur.[ExpiresAt] > GETUTCDATE())
                    UNION
                    SELECT r.[Name]
                    FROM [dbo].[OrganizationUserRoles] our
                    INNER JOIN [dbo].[Roles] r ON our.[RoleId] = r.[Id]
                    WHERE our.[UserId] = u.[Id]
                      AND our.[ApplicationId] = @ApplicationId
                      AND our.[IsActive] = 1
                      AND (our.[ExpiresAt] IS NULL OR our.[ExpiresAt] > GETUTCDATE())
                ) x
            ) rn
            WHERE {filter}
            ORDER BY {orderBy}
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;";

        using var multi = await connection.QueryMultipleAsync(sql, new
        {
            ApplicationId = applicationId,
            SearchPattern = searchPattern,
            Offset = offset,
            PageSize = pageSize
        });

        var totalCount = await multi.ReadSingleAsync<int>();
        var users = (await multi.ReadAsync<ApplicationUserRow>()).ToList();

        return (users, totalCount);
    }

    private static readonly IReadOnlyDictionary<string, string[]> ApplicationOrganizationSortColumns = SortSql.Map(
        (SortFields.ApplicationOrganizations.Name, ["o.[Name]"]),
        (SortFields.ApplicationOrganizations.Code, ["o.[Code]"]),
        (SortFields.ApplicationOrganizations.EnabledAt, ["oa.[EnabledAt]"]),
        (SortFields.ApplicationOrganizations.ExpiresAt, ["oa.[ExpiresAt]"]),
        (SortFields.ApplicationOrganizations.IsActive, ["oa.[IsActive]"]),
        (SortFields.ApplicationOrganizations.OrganizationIsActive, ["o.[IsActive]"]),
        (SortFields.ApplicationOrganizations.MemberCount, ["[MemberCount]"]));

    /// <inheritdoc />
    public async Task<(IReadOnlyList<ApplicationOrganizationRow> Organizations, int TotalCount)> GetOrganizationsPagedAsync(
        Guid applicationId,
        int pageNumber,
        int pageSize,
        string? searchTerm,
        string? sortBy,
        SortDirection sortDirection,
        CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var offset = (pageNumber - 1) * pageSize;
        var searchPattern = string.IsNullOrEmpty(searchTerm) ? null : $"%{searchTerm}%";
        var orderBy = SortSql.OrderBy(
            ApplicationOrganizationSortColumns, sortBy, sortDirection, "o.[Name]", "o.[Id]");

        // Inactive enablement links are included so admins can see disabled tenants.
        var sql = $@"
            SELECT COUNT(1)
            FROM [dbo].[OrganizationApplications] oa
            INNER JOIN [dbo].[Organizations] o ON oa.[OrganizationId] = o.[Id]
            WHERE oa.[ApplicationId] = @ApplicationId
              AND (@SearchPattern IS NULL OR
                   o.[Name] LIKE @SearchPattern OR
                   o.[Code] LIKE @SearchPattern);

            SELECT
                o.[Id] AS [OrganizationId],
                o.[Code],
                o.[Name],
                o.[LogoUrl],
                o.[IsActive] AS [OrganizationIsActive],
                oa.[IsActive] AS [LinkIsActive],
                oa.[EnabledAt],
                oa.[ExpiresAt],
                (SELECT COUNT(1) FROM [dbo].[OrganizationUsers] ou
                 WHERE ou.[OrganizationId] = o.[Id] AND ou.[IsActive] = 1) AS [MemberCount]
            FROM [dbo].[OrganizationApplications] oa
            INNER JOIN [dbo].[Organizations] o ON oa.[OrganizationId] = o.[Id]
            WHERE oa.[ApplicationId] = @ApplicationId
              AND (@SearchPattern IS NULL OR
                   o.[Name] LIKE @SearchPattern OR
                   o.[Code] LIKE @SearchPattern)
            ORDER BY {orderBy}
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;";

        using var multi = await connection.QueryMultipleAsync(sql, new
        {
            ApplicationId = applicationId,
            SearchPattern = searchPattern,
            Offset = offset,
            PageSize = pageSize
        });

        var totalCount = await multi.ReadSingleAsync<int>();
        var organizations = (await multi.ReadAsync<ApplicationOrganizationRow>()).ToList();

        return (organizations, totalCount);
    }

    private record PermissionDto
    {
        public Guid Id { get; init; }
        public Guid? ApplicationId { get; init; }
        public Guid? ParentId { get; init; }
        public string Code { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string? Description { get; init; }
        public byte Level { get; init; }
        public bool IsWildcard { get; init; }
        public bool IsActive { get; init; }
        public DateTime CreatedAt { get; init; }
        public Guid CreatedBy { get; init; }
        public DateTime? ModifiedAt { get; init; }
        public Guid? ModifiedBy { get; init; }

        public Permission ToEntity() => new(
            Id,
            ApplicationId,
            Code,
            Name,
            Description,
            ParentId,
            Level,
            IsWildcard,
            IsActive,
            CreatedAt,
            CreatedBy,
            ModifiedAt,
            ModifiedBy);
    }
}
