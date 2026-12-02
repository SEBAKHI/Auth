-- Delegated access between applications (OI-293, OAuth token exchange, RFC 8693). One row means:
-- the target application lets the actor application act for its signed-in users, each with that
-- user's own permissions in the target. The actor proves who it is with a key of purpose 3
-- (delegation) in ApplicationMachineKeys; a row opens nothing for an application without one.
--
-- An application is closed to every actor until its administrator opens it: no row, no access.
-- Closing deletes the row, so the table holds only what is open now; the audit log keeps the
-- history (application.delegation.opened / application.delegation.closed).
--
-- No CHECK that target and actor differ, as for every rule this API enforces itself (a CHECK's
-- stored text is what schema compares report as drift); the API refuses a row whose actor is its
-- own target. No ON DELETE CASCADE: applications are soft-deleted, so their rows outlive the
-- delete, and closing one stays possible whatever happened to its actor.
CREATE TABLE [dbo].[ApplicationDelegationGrants]
(
    [TargetApplicationId] UNIQUEIDENTIFIER NOT NULL,
    [ActorApplicationId] UNIQUEIDENTIFIER NOT NULL,
    [CreatedAt] DATETIME2 NOT NULL,
    [CreatedBy] UNIQUEIDENTIFIER NULL,

    CONSTRAINT [PK_ApplicationDelegationGrants] PRIMARY KEY CLUSTERED ([TargetApplicationId], [ActorApplicationId]),
    CONSTRAINT [FK_ApplicationDelegationGrants_Target] FOREIGN KEY ([TargetApplicationId])
        REFERENCES [dbo].[Applications]([Id]),
    CONSTRAINT [FK_ApplicationDelegationGrants_Actor] FOREIGN KEY ([ActorApplicationId])
        REFERENCES [dbo].[Applications]([Id])
);
GO
