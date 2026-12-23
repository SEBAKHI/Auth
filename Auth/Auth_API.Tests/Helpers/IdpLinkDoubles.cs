using Auth.Infrastructure.Persistence;

namespace Auth_API.Tests.Helpers;

/// <summary>What a second factor's upgrade reads first: the SSO session the caller's refresh tokens name.</summary>
internal static class IdpLinkDoubles
{
    internal static readonly Guid Linked = Guid.Parse("1d9f0c52-6a34-4d1e-9a57-0c1f5f3f8a11");

    /// <summary>The linked SSO session for that read, and null (no row) for every other command.</summary>
    public static object? Row(RecordedCommand command) =>
        command.CommandText == TwoFactorStateStore.LinkedIdpSessionsSql ? new { IdpSessionId = Linked } : null;
}
