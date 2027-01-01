CREATE TABLE [dbo].[Applications]
(
    [Id] UNIQUEIDENTIFIER NOT NULL CONSTRAINT [DF_Applications_Id] DEFAULT NEWID(),
    [Code] NVARCHAR(50) NOT NULL,
    [Name] NVARCHAR(200) NOT NULL,
    [Description] NVARCHAR(500) NULL,
    [BaseUrl] NVARCHAR(500) NULL,
    [LogoUrl] NVARCHAR(500) NULL,
    [ContactEmail] NVARCHAR(255) NULL,
    [IsActive] BIT NOT NULL CONSTRAINT [DF_Applications_IsActive] DEFAULT 1,
    -- RETIRED, still written and read so the API contract does not break: no registration path
    -- ever consulted this, and none can - sign-up carries no application identity. The switch that
    -- works is Registration:AllowSelfRegistration in system settings, applied per server.
    [AllowSelfRegistration] BIT NOT NULL CONSTRAINT [DF_Applications_AllowSelfRegistration] DEFAULT 0,
    [RequireEmailVerification] BIT NOT NULL CONSTRAINT [DF_Applications_RequireEmailVerification] DEFAULT 0,
    -- The administrator's choice, off by default (S23): when 1, authorize, the code exchange and every
    -- refresh of this application require a session that proved two factors. While
    -- IdentityProvider:ApplicationMfaEnforcement is Monitor the server only logs who would be stopped.
    [RequireTwoFactor] BIT NOT NULL CONSTRAINT [DF_Applications_RequireTwoFactor] DEFAULT 0,
    [SessionTimeoutMinutes] INT NOT NULL CONSTRAINT [DF_Applications_SessionTimeoutMinutes] DEFAULT 60,
    [MaxConcurrentSessions] INT NOT NULL CONSTRAINT [DF_Applications_MaxConcurrentSessions] DEFAULT 5,
    [ReauthenticationMaxAgeMinutes] INT NULL,   -- step-up: require re-auth if the SSO session is older than this (NULL = disabled)
    [CreatedAt] DATETIME2 NOT NULL CONSTRAINT [DF_Applications_CreatedAt] DEFAULT GETUTCDATE(),
    [CreatedBy] UNIQUEIDENTIFIER NOT NULL,
    [ModifiedAt] DATETIME2 NULL,
    [ModifiedBy] UNIQUEIDENTIFIER NULL,
    [IsDeleted] BIT NOT NULL CONSTRAINT [DF_Applications_IsDeleted] DEFAULT 0,
    [DeletedAt] DATETIME2 NULL,
    [DeletedBy] UNIQUEIDENTIFIER NULL,
    [AccessMode] TINYINT NOT NULL CONSTRAINT [DF_Applications_AccessMode] DEFAULT 2,
    -- The OAuth scopes an administrator allowed beyond openid, space-delimited in
    -- canonical order ("profile email phone"). NULL means openid only, which is
    -- what every row written before this column reads as.
    [AllowedScopes] NVARCHAR(200) NULL,
    -- Organization creation from the application (authorize with
    -- create_organization=true): off by default. The creator role is one of this
    -- application's roles, granted inside the new organization. Deliberately NOT
    -- a foreign key: a role is hard-deleted, and a key would turn that delete
    -- into an error; the role is re-checked every time it is used instead.
    [AllowOrganizationCreation] BIT NOT NULL CONSTRAINT [DF_Applications_AllowOrganizationCreation] DEFAULT (0),
    [OrganizationCreatorRoleId] UNIQUEIDENTIFIER NULL,
    -- The dark-mode logo; NULL means the light-mode logo is shown in both
    -- modes. Declared last so DacFx appends it instead of rebuilding the table.
    [LogoUrlDark] NVARCHAR(500) NULL,
    -- The address in the application that starts its own sign-in (OpenID Connect
    -- Core 1.0 §4, "Initiating Login from a Third Party"): where an invitee is sent
    -- after accepting an invitation that gave them a role in this application.
    -- NULL means none. Declared last for the same reason as LogoUrlDark.
    [InitiateLoginUri] NVARCHAR(500) NULL,
    -- Whether the application's own server, with its machine key and no user, may obtain the
    -- machine scope organizations.read.all: reading the directory of every organization that
    -- enabled the application. On by default, existing rows included (owner decision D-202-2);
    -- a platform administrator switches it off per application. Declared last for the same
    -- reason as LogoUrlDark; the default is named so DacFx can add it to existing rows.
    [AllowMachineOrganizationsRead] BIT NOT NULL CONSTRAINT [DF_Applications_AllowMachineOrganizationsRead] DEFAULT (1),
    -- The application's own appearance: the same JSON as PlatformSettings.Theme (colours,
    -- radius, menu accent, control and table row heights). NULL means none was ever saved.
    -- Declared last for the same reason as LogoUrlDark.
    [Theme] NVARCHAR(MAX) NULL,
    -- Whether that appearance replaces the platform's on the accounts pages this application
    -- sends people to. Off by default, existing rows included; switching it off keeps [Theme].
    -- Declared last, with a named default, for the same reasons as AllowMachineOrganizationsRead.
    [ThemeEnabled] BIT NOT NULL CONSTRAINT [DF_Applications_ThemeEnabled] DEFAULT (0),
    -- The height, in CSS pixels, the application's logo is shown at on its sign-in pages: the
    -- area it takes on the page, never the image. NULL = none chosen, the shipped default
    -- (LogoHeights in Auth.Domain). Declared last for the same reason as LogoUrlDark.
    [LogoHeightPx] INT NULL,
    -- Where this server posts a logout token when one of the application's sessions ends
    -- (OpenID Connect Back-Channel Logout 1.0, OI-155 PR B2). NULL = the application is not told.
    -- Declared last for the same reason as LogoUrlDark.
    [BackchannelLogoutUri] NVARCHAR(500) NULL,
    -- The address of the protected resource this application is the client of (RFC 8707
    -- resource indicator; an MCP server's address, OI-293 P1). When set, authorize accepts a
    -- sign-in only when the request names exactly this address, and the token endpoint refuses
    -- another one. NULL = none: the resource parameter is ignored, as before it existed.
    -- Unique among the applications that have one (UX_Applications_ResourceUri).
    -- Compared byte for byte (BIN2), as the code matches it (ordinal).
    -- Declared last for the same reason as LogoUrlDark.
    [ResourceUri] NVARCHAR(500) COLLATE Latin1_General_100_BIN2 NULL,
    -- The role of this application every person receives once, scoped to it, when they enter
    -- it while it is open to everyone (OI-293 P3); NULL = none, the default. Deliberately NOT a
    -- foreign key, for the reason given for OrganizationCreatorRoleId: a role is hard-deleted,
    -- and the role is re-checked every time it is given. Who received it is recorded in
    -- ApplicationDefaultRoleGrants. Declared last for the same reason as LogoUrlDark.
    [DefaultMemberRoleId] UNIQUEIDENTIFIER NULL,
    -- Whether the pages this application sends people to have the panel beside the sign-in form
    -- (OI-348). Shown by default, existing rows included; hidden, they have none, whatever design
    -- is active, and the application's own design stays as it is for when it is shown again.
    -- Declared last, with a named default, for the same reasons as AllowMachineOrganizationsRead.
    [LoginPanelShown] BIT NOT NULL CONSTRAINT [DF_Applications_LoginPanelShown] DEFAULT (1),
    -- Whether the platform's logo stands in the corner of those pages while the application hides
    -- its panel; read only then: beside a panel, the design's own choice rules, and where only the
    -- platform hides its panel the logo stands. Shown by default.
    -- Declared last, with a named default, for the same reasons as AllowMachineOrganizationsRead.
    [LoginPlatformLogoShown] BIT NOT NULL CONSTRAINT [DF_Applications_LoginPlatformLogoShown] DEFAULT (1),
    -- The icon the browser tab shows on the pages this application sends people to (OI-353),
    -- as PlatformSettings.FaviconUrl; NULL means its logo stands in.
    -- Declared last for the same reason as LogoUrlDark.
    [FaviconUrl] NVARCHAR(500) NULL,

    CONSTRAINT [PK_Applications] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [UQ_Applications_Code] UNIQUE ([Code]),
    CONSTRAINT [CK_Applications_ThemeIsJson] CHECK ([Theme] IS NULL OR ISJSON([Theme]) = 1),
    -- The range of LogoHeights.MinPx and LogoHeights.MaxPx.
    CONSTRAINT [CK_Applications_LogoHeightPx] CHECK ([LogoHeightPx] IS NULL OR ([LogoHeightPx] >= 24 AND [LogoHeightPx] <= 120))
);
GO

-- IsActive and AccessMode are two independent switches, and IsActive wins:
--   IsActive  = is the application switched on at all? Off means nobody signs
--               in and no token refreshes, not even for invited users.
--   AccessMode= when it IS on, who may sign in?
--                 1 = Everyone   - any authenticated platform user
--                 2 = Restricted - only users with an active row in
--                                  ApplicationUserAccess (the default for new
--                                  applications; also implies the application
--                                  has no enabled organizations)

-- Indexes
CREATE NONCLUSTERED INDEX [IX_Applications_Code]
ON [dbo].[Applications] ([Code])
WHERE [IsDeleted] = 0;
GO

CREATE NONCLUSTERED INDEX [IX_Applications_IsActive]
ON [dbo].[Applications] ([IsActive]);
GO

CREATE NONCLUSTERED INDEX [IX_Applications_AccessMode]
ON [dbo].[Applications] ([AccessMode])
WHERE [IsDeleted] = 0;
GO

-- OI-293 P1: one resource address names one application, so a token for it names
-- its client. Soft-deleted rows included, as for the code: a deleted application's
-- address is not claimed by another. Backstop of the save's own check.
CREATE UNIQUE NONCLUSTERED INDEX [UX_Applications_ResourceUri]
ON [dbo].[Applications] ([ResourceUri])
WHERE [ResourceUri] IS NOT NULL;
GO
