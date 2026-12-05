namespace Auth.Domain.Enums;

/// <summary>
/// What an application key may authenticate (OI-171, owner decision D-171-2 (a)): one purpose per
/// key, so a key that sits on an internet-facing web server cannot also obtain machine tokens,
/// and a batch job's key cannot redeem a person's sign-in. Stored as its number.
/// </summary>
public enum MachineKeyPurpose
{
    /// <summary>
    /// The <c>client_credentials</c> grant: the application's own server obtains a machine token.
    /// Every key created before purposes existed is this one.
    /// </summary>
    Machine = 1,

    /// <summary>
    /// The <c>authorization_code</c> and <c>refresh_token</c> grants of a server-side web
    /// application (a Backend-for-Frontend): the server proves who it is while it redeems a
    /// person's code and renews that person's tokens.
    /// </summary>
    SignIn = 2,

    /// <summary>
    /// The OAuth token-exchange grant (RFC 8693, OI-293): a server that acts for its own
    /// signed-in users, each with exactly that person's permissions, in the applications that
    /// opened themselves to this key's application (the delegation pairs). It authenticates that
    /// grant and nothing else: the other grants and the server sign-out refuse it, as the
    /// token-exchange grant refuses every other purpose. Created only by a caller who may also
    /// open applications to it (<c>apikeys:create</c> and <c>applications:update</c>), because a
    /// key of this purpose is half of what lets one application act in another.
    /// </summary>
    Delegation = 3
}
