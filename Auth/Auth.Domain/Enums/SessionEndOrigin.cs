namespace Auth.Domain.Enums;

/// <summary>
/// Who ended a session, as far as the application that held it is concerned (OI-155 PR B2).
/// Back-channel logout tells an application about a session it did not end itself.
/// </summary>
public enum SessionEndOrigin
{
    /// <summary>
    /// Anything but the application's own request: the person, an administrator, a password
    /// change, a sign-out elsewhere, a policy. The application is told. The default: telling an
    /// application of its own action is harmless, missing a notice is the failure to avoid.
    /// </summary>
    Elsewhere = 0,

    /// <summary>
    /// The application's own request, which learns of the end from the answer: its refresh
    /// refused, its token revoked, its own session in its server sign-out, its code exchange
    /// that found the SSO session ended. The application is not told again.
    /// </summary>
    ThisApplication = 1,
}
