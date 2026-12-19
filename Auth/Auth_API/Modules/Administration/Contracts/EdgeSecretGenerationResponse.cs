namespace Auth_API.Modules.Administration.Contracts;

/// <summary>
/// The API Gateway's new edge secret (OI-332 PR 2), returned once: put it in the rule of the proxy in front of the
/// gateway, as the value of the proof header it adds to every request, then restart the gateway. It is never shown
/// again.
/// </summary>
public record EdgeSecretGenerationResponse
{
    /// <summary>The secret: 43 characters of base64url.</summary>
    public string Secret { get; init; } = string.Empty;
}
