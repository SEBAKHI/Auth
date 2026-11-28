namespace Auth.Domain.ReadModels.Authentication;

/// <summary>
/// What the back-channel logout sender needs of an application (OI-155 PR B2): its code (the
/// logout token's audience), whether it is switched on, and where it asked to be told. A read
/// model rather than the <c>Application</c> aggregate: the sender reads it for every ended session
/// of a mass event, and the aggregate's allowlists are three more reads it never uses.
/// </summary>
/// <param name="ApplicationId">The application.</param>
/// <param name="Code">Its code, the <c>aud</c> of its access tokens and of its logout tokens.</param>
/// <param name="IsActive">Whether it is switched on; a switched-off application is told nothing.</param>
/// <param name="BackchannelLogoutUri">Its registered address; null when it is told nothing.</param>
public sealed record BackchannelLogoutRegistration(
    Guid ApplicationId,
    string Code,
    bool IsActive,
    string? BackchannelLogoutUri);
