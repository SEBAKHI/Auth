namespace Auth.Application.Interfaces;

/// <summary>
/// Gives a person an application's default role for new members, once, at their entry into the
/// application (OI-293 P3).
/// </summary>
/// <remarks>
/// A person enters an application only through the authorization code exchange and the token
/// exchange: those two grants call this, each after every refusal that decides whether the person
/// may enter and before the claims of the token it mints are read, so the token already carries
/// the role. Nothing else calls it: authorize issues no token, and a refresh renews an entry that
/// already happened.
/// </remarks>
public interface IDefaultMemberRoleGranter
{
    /// <summary>
    /// Gives <paramref name="application"/>'s default role to <paramref name="userId"/> when the
    /// application is open to everyone, names a default role that is usable now, and the person
    /// has not received the application's default role before. Never fails the entry: any fault
    /// other than the caller's cancellation is logged and the entry goes on without the role, to
    /// be tried again at the next one.
    /// </summary>
    Task GrantOnEntryAsync(
        Domain.Entities.Application application,
        Guid userId,
        CancellationToken cancellationToken);
}
