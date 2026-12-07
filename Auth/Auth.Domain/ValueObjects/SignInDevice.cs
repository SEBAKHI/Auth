namespace Auth.Domain.ValueObjects;

/// <summary>
/// The browser a sign-in is told apart by in the device ledger and the new-device notice,
/// when it is not the one the sign-in's own request names (OI-305, owner decision D-305-1
/// (b)): a public client redeeming a code without an identifier of its own is named by the
/// browser that signed in and asked for the code.
/// </summary>
/// <remarks>
/// Recognition only, like <see cref="SignInOrigin"/>: both members are client-supplied, and
/// nothing may ever authorize on them.
/// </remarks>
/// <param name="DeviceId">The browser's own identifier (<c>X-Device-Id</c>).</param>
/// <param name="UserAgent">The browser's <c>User-Agent</c> header.</param>
public readonly record struct SignInDevice(string? DeviceId, string? UserAgent);
