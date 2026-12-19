using Auth.Infrastructure.Authentication;

namespace Auth_Setup;

/// <summary>
/// The seeded administrator's password, hashed as the API verifies it: Argon2id at the default parameters, unpeppered,
/// and checked against its own input before it is printed. The setup tool runs alone, outside the API, so its one hash
/// takes none of the API's Argon2id permits (OI-329, T8).
/// </summary>
public static class SeededAdministratorPassword
{
    /// <summary>The hash of <paramref name="password"/>; null when it did not verify against its own input.</summary>
    public static string? Hash(string password)
    {
        var hasher = Argon2PasswordHasher.CreateDefault();
        var hash = hasher.HashPassword(password);

        return hasher.VerifyPassword(password, hash) ? hash : null;
    }
}
