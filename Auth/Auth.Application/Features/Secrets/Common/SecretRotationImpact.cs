using Auth.Application.DTOs;
using Auth.Domain.Enums;
using Auth.Domain.ReadModels.Secrets;

namespace Auth.Application.Features.Secrets.Common;

/// <summary>
/// Turns the raw credential counts into the per-operation blast radius an
/// administrator is shown before confirming.
/// </summary>
/// <remarks>
/// The three keys break genuinely different things, and the old single warning
/// ("regenerating signing keys invalidates all existing tokens") was wrong for
/// two of them. Rotating the RSA key forces a token refresh but signs nobody
/// out, because refresh tokens are opaque and unsigned. Replacing the HMAC key at
/// once (an emergency) is the one that signs everybody out, and it also kills every
/// link, code and sign-in in flight, because all of them are fingerprinted under it;
/// since the keyring (S11), a scheduled rotation of that key breaks almost nothing.
/// Rotating the gateway token invalidates no user credential whatsoever; it takes
/// the whole API offline until both processes carry the new value. Rotating the
/// gateway's forwarding key (OI-332) takes nothing offline and signs nobody out.
/// </remarks>
public static class SecretRotationImpact
{
    /// <summary>
    /// Builds the impact report for one operation from a single snapshot.
    /// </summary>
    /// <param name="operation">The operation being confirmed.</param>
    /// <param name="snapshot">Live counts read in one round trip.</param>
    /// <param name="approvalExpiresAt">When the confirmation stops being spendable.</param>
    public static SecretRotationImpactDto Build(
        SecretOperation operation,
        SecretRotationImpactSnapshot snapshot,
        DateTime approvalExpiresAt) => Build(operation, action: null, snapshot, approvalExpiresAt);

    /// <summary>
    /// Builds the impact report for one operation, and for an HMAC keyring change, for
    /// the action it confirms (S11): the same operation confirms changes that break
    /// nothing (stage, discard), changes that break only what outlives the overlap
    /// window (promote, reinstate), and changes that break everything computed under
    /// the old keys (an emergency, the generate/import aliases, the retire of a key
    /// still in its window).
    /// </summary>
    /// <param name="operation">The operation being confirmed.</param>
    /// <param name="action">The keyring action it confirms; null for every other confirmation and for the aliases.</param>
    /// <param name="snapshot">Live counts read in one round trip.</param>
    /// <param name="approvalExpiresAt">When the confirmation stops being spendable.</param>
    /// <param name="retiredKeyStillAccepted">For a retire of a signing key, whether the key is still accepted now (S12).</param>
    public static SecretRotationImpactDto Build(
        SecretOperation operation,
        KeyringAction? action,
        SecretRotationImpactSnapshot snapshot,
        DateTime approvalExpiresAt,
        bool retiredKeyStillAccepted = true) => (operation, action) switch
        {
            // The signing keyring (S12) first: its actions cost differently from the HMAC ones.
            (SecretOperation.GenerateRsaKey or SecretOperation.ImportRsaKey, { } signing) =>
                ForSigningKeyring(operation, signing, snapshot, approvalExpiresAt, retiredKeyStillAccepted),

            (_, KeyringAction.Stage or KeyringAction.StageImport or KeyringAction.DiscardNext) => new SecretRotationImpactDto
            {
                // A staged key only verifies, and a discarded one never issued: nothing
                // anyone holds stops working.
                Operation = operation,
                ApprovalExpiresAt = approvalExpiresAt,
                AffectedUsers = 0,
                Details = [],
                RequiresApiRestart = false,
                RequiresGatewayReconfiguration = false
            },

            (_, KeyringAction.Promote or KeyringAction.Reinstate) => new SecretRotationImpactDto
            {
                // The old key keeps verifying through the overlap window, so only a
                // credential that outlives the window, and is not renewed before it ends,
                // signs in again (D-S11B-2).
                Operation = operation,
                ApprovalExpiresAt = approvalExpiresAt,
                AffectedUsers = snapshot.UsersWithRefreshTokensBeyondOverlap,
                Details =
                [
                    new SecretRotationImpactItemDto(
                        SecretRotationImpactCodes.UsersBeyondOverlap,
                        snapshot.UsersWithRefreshTokensBeyondOverlap),
                    new SecretRotationImpactItemDto(
                        SecretRotationImpactCodes.SsoSessionsBeyondOverlap,
                        snapshot.UsersWithSsoSessionsBeyondOverlap)
                ],
                RequiresApiRestart = false,
                RequiresGatewayReconfiguration = false
            },

            (_, KeyringAction.Retire) => new SecretRotationImpactDto
            {
                // Whatever the key still verifies stops now; webhook keys are not listed,
                // because a retire is refused while any still needs the key.
                Operation = operation,
                ApprovalExpiresAt = approvalExpiresAt,
                AffectedUsers = snapshot.UsersWithActiveRefreshTokens,
                Details = EveryHmacCredential(snapshot),
                RequiresApiRestart = false,
                RequiresGatewayReconfiguration = false
            },

            (SecretOperation.GenerateHmacKey or SecretOperation.ImportHmacKey, _) => new SecretRotationImpactDto
            {
                // An emergency, or the generate/import aliases of one: everything computed
                // under the old keys stops now, except webhook keys, which keep validating
                // for 90 days and are re-fingerprinted on their next use.
                Operation = operation,
                ApprovalExpiresAt = approvalExpiresAt,
                AffectedUsers = snapshot.UsersWithActiveRefreshTokens,
                Details =
                [
                    .. EveryHmacCredential(snapshot),
                    new SecretRotationImpactItemDto(
                        SecretRotationImpactCodes.WebhookKeysInGrace,
                        snapshot.ActiveWebhookKeys)
                ],
                RequiresApiRestart = false,
                RequiresGatewayReconfiguration = false
            },

            _ => BuildForOtherKeys(operation, snapshot, approvalExpiresAt)
        };

    // A change of the signing keyring (S12). A stage or a discard breaks nothing and needs the
    // API restarted to take effect here; a scheduled promote breaks nothing, since the old key is
    // still accepted for a day; an emergency, and the retire of a key still in its window, refuse
    // every token the old key signed, as a replaced key always did.
    private static SecretRotationImpactDto ForSigningKeyring(
        SecretOperation operation,
        KeyringAction action,
        SecretRotationImpactSnapshot snapshot,
        DateTime approvalExpiresAt,
        bool retiredKeyStillAccepted) => action switch
        {
            KeyringAction.Stage or KeyringAction.StageImport or KeyringAction.DiscardNext =>
                NothingBreaks(operation, approvalExpiresAt, requiresApiRestart: true),
            KeyringAction.Promote =>
                NothingBreaks(operation, approvalExpiresAt, requiresApiRestart: false),
            KeyringAction.Retire when !retiredKeyStillAccepted =>
                NothingBreaks(operation, approvalExpiresAt, requiresApiRestart: false),
            KeyringAction.Retire =>
                SigningKeyReplaced(operation, snapshot, approvalExpiresAt, requiresApiRestart: false),
            _ => SigningKeyReplaced(operation, snapshot, approvalExpiresAt, requiresApiRestart: true)
        };

    private static SecretRotationImpactDto NothingBreaks(
        SecretOperation operation, DateTime approvalExpiresAt, bool requiresApiRestart) => new()
        {
            Operation = operation,
            ApprovalExpiresAt = approvalExpiresAt,
            AffectedUsers = 0,
            Details = [],
            RequiresApiRestart = requiresApiRestart,
            RequiresGatewayReconfiguration = false
        };

    // Every token the old signing key signed is refused: everyone holding one meets a rejected
    // request and refreshes. Refresh tokens are opaque and unsigned, so nobody is signed out.
    private static SecretRotationImpactDto SigningKeyReplaced(
        SecretOperation operation,
        SecretRotationImpactSnapshot snapshot,
        DateTime approvalExpiresAt,
        bool requiresApiRestart) => new()
        {
            Operation = operation,
            ApprovalExpiresAt = approvalExpiresAt,
            // The blast radius is everyone with a live session: each of them
            // meets at least one rejected request before the session ends.
            AffectedUsers = snapshot.UsersWithActiveSessions,
            Details =
            [
                new SecretRotationImpactItemDto(
                    SecretRotationImpactCodes.UsersWithLiveAccessTokens,
                    snapshot.UsersWithLiveAccessTokens),
                new SecretRotationImpactItemDto(
                    SecretRotationImpactCodes.UsersWithActiveSessions,
                    snapshot.UsersWithActiveSessions)
            ],
            RequiresApiRestart = requiresApiRestart,
            RequiresGatewayReconfiguration = false
        };

    // Every credential class computed under the HMAC keyring, except webhook keys.
    private static IReadOnlyList<SecretRotationImpactItemDto> EveryHmacCredential(SecretRotationImpactSnapshot snapshot) =>
    [
        new(SecretRotationImpactCodes.UsersSignedOut, snapshot.UsersWithActiveRefreshTokens),
        new(SecretRotationImpactCodes.UsersWithSsoSessions, snapshot.UsersWithActiveIdpSessions),
        new(SecretRotationImpactCodes.PendingPasswordResets, snapshot.PendingPasswordResets),
        new(SecretRotationImpactCodes.PendingInvitations, snapshot.PendingInvitations),
        new(SecretRotationImpactCodes.PendingTwoFactorChallenges, snapshot.PendingTwoFactorChallenges),
        new(SecretRotationImpactCodes.PendingEmailCodes, snapshot.PendingEmailCodes),
        new(SecretRotationImpactCodes.PendingRegistrations, snapshot.PendingRegistrations),
        new(SecretRotationImpactCodes.PendingAuthorizations,
            snapshot.PendingAuthorizationCodes + snapshot.PendingAuthorizationRequests)
    ];

    // The RSA key's aliases and the gateway token: their impact does not depend on a keyring action.
    private static SecretRotationImpactDto BuildForOtherKeys(
        SecretOperation operation,
        SecretRotationImpactSnapshot snapshot,
        DateTime approvalExpiresAt) => operation switch
        {
            // The generate/rsa and import/rsa aliases (S12): a stage and an emergency, effective
            // at the next restart, as a replaced key always was.
            SecretOperation.GenerateRsaKey or SecretOperation.ImportRsaKey =>
                SigningKeyReplaced(operation, snapshot, approvalExpiresAt, requiresApiRestart: true),

            // The gateway's forwarding key (OI-332): no credential is invalidated and no request is
            // refused for it. Between the API's restart and the gateway's, the gateway's proofs do not
            // verify, so every request is counted on the gateway's own address: restart it right after.
            SecretOperation.GenerateForwardingKey => new SecretRotationImpactDto
            {
                Operation = operation,
                ApprovalExpiresAt = approvalExpiresAt,
                AffectedUsers = 0,
                Details = [],
                RequiresApiRestart = true,
                RequiresGatewayReconfiguration = true
            },

            // The gateway's edge secret (OI-332 PR 2): no credential is computed under it, no request is refused for
            // it, and the API, which writes it and loads it with the secrets file, never uses it. Until the proxy's rule and the gateway both carry the new value, every
            // visitor behind the proxy is counted on the proxy's addresses: put it in the rule, then restart the gateway.
            SecretOperation.GenerateEdgeSecret => new SecretRotationImpactDto
            {
                Operation = operation,
                ApprovalExpiresAt = approvalExpiresAt,
                AffectedUsers = 0,
                Details = [],
                RequiresApiRestart = false,
                RequiresGatewayReconfiguration = true
            },

            // Gateway token: no user credential is invalidated, but the API stops
            // accepting proxied traffic until the gateway carries the same value,
            // so everyone with a live session is locked out meanwhile.
            SecretOperation.GenerateGatewayToken or SecretOperation.ImportGatewayToken => new SecretRotationImpactDto
            {
                Operation = operation,
                ApprovalExpiresAt = approvalExpiresAt,
                AffectedUsers = snapshot.UsersWithActiveSessions,
                Details =
                [
                    new SecretRotationImpactItemDto(
                        SecretRotationImpactCodes.UsersWithActiveSessions,
                        snapshot.UsersWithActiveSessions)
                ],
                RequiresApiRestart = true,
                RequiresGatewayReconfiguration = true
            },

            // An operation with no case of its own never borrows another's blast radius (OI-332 PR 2).
            _ => throw new ArgumentOutOfRangeException(
                nameof(operation), operation, "No rotation impact is defined for this secret operation.")
        };
}
