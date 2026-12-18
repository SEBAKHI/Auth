CREATE TABLE [dbo].[AuthorizationRequests]
(
    [Id] UNIQUEIDENTIFIER NOT NULL CONSTRAINT [DF_AuthorizationRequests_Id] DEFAULT NEWID(),
    [HandleHash] NVARCHAR(500) NOT NULL,      -- HMAC-SHA256 hash of the handle; the plain handle is never stored
    [ApplicationId] UNIQUEIDENTIFIER NOT NULL,
    -- The authorize parameters as the handler validated them, one column each.
    -- Never the raw query string: every value here already passed the checks a
    -- resume re-runs, and each column is bounded.
    [ClientId] NVARCHAR(100) NOT NULL,        -- client_id as sent (an application code)
    [ResponseType] NVARCHAR(20) NOT NULL,     -- response_type ("code")
    [RedirectUri] NVARCHAR(500) NOT NULL,     -- redirect_uri, an exact registered URI
    [CodeChallenge] NVARCHAR(128) NOT NULL,   -- code_challenge (PKCE S256)
    [CodeChallengeMethod] NVARCHAR(10) NOT NULL, -- code_challenge_method ("S256")
    [State] NVARCHAR(512) NULL,               -- state, verbatim
    [Prompt] NVARCHAR(50) NULL,               -- prompt, as the recognised values in canonical order
    [MaxAge] INT NULL,                        -- max_age, parsed; NULL when absent or malformed
    [Scope] NVARCHAR(200) NOT NULL,           -- scope, as the canonical requested set
    [CreateOrganization] BIT NOT NULL,        -- create_organization=true
    [CreatedAt] DATETIME2 NOT NULL CONSTRAINT [DF_AuthorizationRequests_CreatedAt] DEFAULT GETUTCDATE(),
    [ExpiresAt] DATETIME2 NOT NULL,
    -- Presentation hints, resolved (PresentationHints): the accounts pages of this
    -- request show in this language and colour mode. NULL when the relying party
    -- named none. Last, and nullable without a default, so the API before them
    -- keeps writing rows while the schema is ahead of it.
    [UiLocale] NVARCHAR(10) NULL,             -- ui_locales, as one supported language code
    [UiTheme] NVARCHAR(10) NULL,              -- ui_theme: light, dark or system
    -- The RFC 8707 resource parameter (OI-293 P1), stored only when authorize checked
    -- it against the application's resource address, so it is that address; a resume
    -- checks it again. NULL for an application without an address. Last, and
    -- nullable without a default, for the same reason as UiLocale.
    [Resource] NVARCHAR(500) NULL,
    -- Where the request counts (OI-326 PR E, R1). While pending, on the network that wrote it, keyed
    -- as the rate limits key it: the browser request barrier's class first when the barrier counted
    -- the request apart, then the network ("[class:]ip:{network}"), and the same for the IPv6 /48
    -- ("[class:]ip48:{network}", NULL for IPv4). Once a sign-in completed it, on that person
    -- (CompletedByUserId), while the person has room. NULL on a row written before them, which no
    -- ceiling counts. Last, and nullable without a default, for the same reason as UiLocale.
    [SourceKey] NVARCHAR(64) NULL,
    [SourceWideKey] NVARCHAR(64) NULL,
    [CompletedByUserId] UNIQUEIDENTIFIER NULL,

    CONSTRAINT [PK_AuthorizationRequests] PRIMARY KEY CLUSTERED ([Id]),
    CONSTRAINT [CK_AuthorizationRequests_UiTheme] CHECK ([UiTheme] IS NULL OR [UiTheme] IN (N'light', N'dark', N'system')),
    -- Pending requests are throwaway artifacts scoped to the client, like the
    -- codes they lead to, so they cascade away with the application.
    CONSTRAINT [FK_AuthorizationRequests_Applications] FOREIGN KEY ([ApplicationId]) REFERENCES [dbo].[Applications]([Id]) ON DELETE CASCADE
);
GO

-- A pending OAuth authorize request, kept while the browser passes through an
-- accounts page (sign-in, registration, organization creation). The page URL
-- carries only client_id and a 256-bit handle (64 lowercase hex), not the whole
-- authorize URL a web application firewall reads as a remote file inclusion
-- (OI-145). Expiry is fixed at creation
-- (IdentityProvider:AuthorizationRequestLifetimeMinutes) and never slides. A row
-- is not deleted when used: the authorize URL it replaces could always be
-- replayed, and the daily sweep removes it once expired. Until then it counts
-- against R1 (OI-326 PR E): on its network while pending, on the person whose
-- sign-in completed it after that, so a used row is never storage without a bound.

CREATE UNIQUE NONCLUSTERED INDEX [UX_AuthorizationRequests_HandleHash]
ON [dbo].[AuthorizationRequests] ([HandleHash]);
GO

CREATE NONCLUSTERED INDEX [IX_AuthorizationRequests_ExpiresAt]
ON [dbo].[AuthorizationRequests] ([ExpiresAt]);
GO

-- R1 (OI-326 PR E): the live pending requests of one network and of one /48, counted
-- before each insert, and the live requests one person completed, counted at each
-- completion. The two source indexes carry CompletedByUserId, so a pending count
-- reads no row of the table.

CREATE NONCLUSTERED INDEX [IX_AuthorizationRequests_SourceKey]
ON [dbo].[AuthorizationRequests] ([SourceKey], [ExpiresAt]) INCLUDE ([CompletedByUserId]);
GO

CREATE NONCLUSTERED INDEX [IX_AuthorizationRequests_SourceWideKey]
ON [dbo].[AuthorizationRequests] ([SourceWideKey], [ExpiresAt]) INCLUDE ([CompletedByUserId]);
GO

CREATE NONCLUSTERED INDEX [IX_AuthorizationRequests_CompletedByUserId]
ON [dbo].[AuthorizationRequests] ([CompletedByUserId], [ExpiresAt]);
GO
