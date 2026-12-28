namespace Auth_API.Modules.Authentication.Contracts;

/// <summary>
/// Request model for token refresh.
/// </summary>
public record RefreshTokenRequest
{
    /// <summary>
    /// Gets the refresh token.
    /// </summary>
    public string RefreshToken { get; init; } = string.Empty;

    /// <summary>
    /// Gets the browser's name for this renewal: a random id, the same until an answer has been stored.
    /// A renewal asked again under it gets the same answer. Read only with the refresh cookie; optional.
    /// </summary>
    public Guid? RenewalId { get; init; }
}
