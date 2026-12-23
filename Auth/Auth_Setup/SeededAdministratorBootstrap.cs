using Auth.Application.Configuration;
using Auth.Domain.ValueObjects;
using ErrorOr;

namespace Auth_Setup;

/// <summary>
/// Builds the script that bootstraps the seeded administrator on a new
/// deployment: the operator's own address, marked confirmed on their word, and the
/// password hash, in one UPDATE keyed on the seeded account's Id.
/// </summary>
/// <remarks>
/// <para>
/// The seed creates the only super-administrator with a placeholder address at a
/// domain that belongs to someone else, and no password. Keyed on the Id, never on
/// the address: the statement is what sets the address, and a deployment where it
/// already ran no longer has the placeholder.
/// </para>
/// <para>
/// The address is confirmed on the operator's word because a password sign-in
/// refuses an unconfirmed address, and on a new server email may not work yet: the
/// only administrator could not sign in at all. What proves the mailbox instead is
/// the emailed code that binding a first second factor needs — so a wrong address
/// fails there, before go-live, and the operator runs the tool again.
/// </para>
/// <para>
/// Run again, it replaces a password, so it does what every replacement does (OI-114): one
/// transaction, the owner's lock first, that ends the account's open sign-in steps, sessions,
/// tokens and single sign-on, writes the time of the change, and refuses the access tokens
/// issued until now, as <see cref="BreakGlassScript"/> does. On a new deployment there is
/// nothing to end.
/// </para>
/// </remarks>
public static class SeededAdministratorBootstrap
{
    /// <summary>The Id the post-deployment script seeds the administrator with.</summary>
    public static readonly Guid SeededAdministratorId = Guid.Parse("00000000-0000-0000-0000-000000000002");

    /// <summary>The reason recorded on the sessions and the tokens the script ends.</summary>
    public const string EndReason = "Password set by Auth_Setup";

    /// <summary>The seed's placeholder address — the one address never accepted.</summary>
    public const string PlaceholderAddress = "admin@company.com";

    /// <summary>
    /// Validates the operator's address with the domain's own rules: trimmed, at
    /// most 254 characters, the address pattern, lower-cased. The placeholder is
    /// refused in any letter case.
    /// </summary>
    public static ErrorOr<Email> ValidateAddress(string address)
    {
        var email = Email.Create(address);
        if (email.IsError)
        {
            return email.Errors;
        }

        if (string.Equals(email.Value.Value, PlaceholderAddress, StringComparison.Ordinal))
        {
            return Error.Validation(
                code: "Setup.PlaceholderAddress",
                description: $"{PlaceholderAddress} is the seed's placeholder at someone else's domain. Give an address whose mailbox you read.");
        }

        return email.Value;
    }

    /// <summary>
    /// The script: one transaction that ends what the replaced password opened, then one
    /// UPDATE of the account, keyed on the seeded Id and on the row not being deleted,
    /// followed by a guard that fails loudly, and changes nothing, when it changed
    /// anything but exactly one row.
    /// </summary>
    /// <param name="email">The validated address.</param>
    /// <param name="passwordHash">The Argon2id hash of the chosen password.</param>
    public static string Build(Email email, string passwordHash)
    {
        ArgumentNullException.ThrowIfNull(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(passwordHash);

        var id = SeededAdministratorId.ToString("D");
        var reason = SqlLiteral.Unicode(EndReason);
        var horizonMinutes = (int)RevocationHorizon.User.TotalMinutes;

        // The lock is the one the API takes for every act of this account, by its name; the
        // rows then go in the order the API takes them, the account last.
        // ToNormalized is the upper-casing the sign-in lookup compares against —
        // never SQL UPPER(), which can differ outside ASCII.
        // The first words are for a client that leaves the option off, as sqlcmd does: without it the
        // database refuses to write a table that has a filtered index.
        return
            "SET QUOTED_IDENTIFIER ON; SET XACT_ABORT ON; BEGIN TRANSACTION;\n" +
            $"DECLARE @U UNIQUEIDENTIFIER = '{id}', @Lock INT, @Ended INT;\n" +
            $"EXEC @Lock = sp_getapplock @Resource = N'Auth.Owner:{id}', @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 15000;\n" +
            "IF @Lock < 0 THROW 50000, N'Another change of this account is still running; nothing was changed. Run this again.', 1;\n" +
            "UPDATE [dbo].[TwoFactorChallenges] SET [UsedAt] = GETUTCDATE() WHERE [UserId] = @U AND [UsedAt] IS NULL;\n" +
            $"UPDATE [dbo].[UserSessions] SET [EndedAt] = GETUTCDATE(), [EndReason] = {reason} WHERE [UserId] = @U AND [EndedAt] IS NULL;\n" +
            "SET @Ended = @@ROWCOUNT;\n" +
            $"UPDATE [dbo].[RefreshTokens] SET [RevokedAt] = GETUTCDATE(), [ReasonRevoked] = {reason} WHERE [UserId] = @U AND [RevokedAt] IS NULL;\n" +
            "UPDATE [dbo].[IdpSessions] SET [RevokedAt] = GETUTCDATE() WHERE [UserId] = @U AND [RevokedAt] IS NULL;\n" +
            "UPDATE [dbo].[Users]\n" +
            $"SET [Email] = {SqlLiteral.Unicode(email.Value)},\n" +
            $"    [NormalizedEmail] = {SqlLiteral.Unicode(email.ToNormalized())},\n" +
            "    [IsEmailConfirmed] = 1,\n" +
            $"    [PasswordHash] = {SqlLiteral.Unicode(passwordHash)},\n" +
            "    [LastPasswordChangeUtc] = GETUTCDATE(),\n" +
            "    [MustChangePassword] = 0\n" +
            $"WHERE [Id] = '{id}'\n" +
            "  AND [IsDeleted] = 0;\n" +
            "IF @@ROWCOUNT <> 1 THROW 50000, N'The seeded administrator is missing or deleted; nothing was changed.', 1;\n" +
            "IF @Ended > 0 INSERT INTO [dbo].[RevokedTokens] ([RevocationType], [RevocationKey], [EffectiveAt], [ExpiresAt])\n" +
            $"VALUES (3, N'{id}', SYSUTCDATETIME(), DATEADD(MINUTE, {horizonMinutes}, SYSUTCDATETIME()));\n" +
            "COMMIT;";
    }
}
