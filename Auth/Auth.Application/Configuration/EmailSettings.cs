namespace Auth.Application.Configuration;

/// <summary>
/// Configuration settings for email service.
/// </summary>
public class EmailSettings
{
    public const string SectionName = "Email";

    /// <summary>
    /// Gets or sets the SMTP server host.
    /// </summary>
    public string SmtpHost { get; set; } = "localhost";

    /// <summary>
    /// Gets or sets the SMTP server port.
    /// </summary>
    public int SmtpPort { get; set; } = 587;

    /// <summary>
    /// Gets or sets whether to use SSL/TLS.
    /// </summary>
    public bool UseSsl { get; set; } = true;

    /// <summary>
    /// Gets or sets the SMTP username.
    /// </summary>
    public string? Username { get; set; }

    /// <summary>
    /// Gets or sets the SMTP password.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>
    /// Gets or sets the sender email address.
    /// </summary>
    public string SenderEmail { get; set; } = "noreply@example.com";

    /// <summary>
    /// Gets or sets the sender display name.
    /// </summary>
    public string SenderName { get; set; } = "Auth System";

    /// <summary>
    /// Gets or sets the OTP expiration in minutes.
    /// </summary>
    public int OtpExpirationMinutes { get; set; } = 15;

    /// <summary>
    /// Gets or sets the password reset token expiration in minutes.
    /// </summary>
    public int ResetTokenExpirationMinutes { get; set; } = 30;

    /// <summary>
    /// Gets or sets the rate limit window in seconds.
    /// </summary>
    public int RateLimitWindowSeconds { get; set; } = 60;

    /// <summary>
    /// Gets or sets the maximum OTP requests per window.
    /// </summary>
    public int MaxOtpRequestsPerWindow { get; set; } = 3;

    /// <summary>
    /// Gets or sets whether email sending is enabled.
    /// When disabled, OTPs are logged instead (for development).
    /// <para>
    /// On by default (owner decision D-78-1), so a deployment without SMTP fails
    /// visibly rather than silently: switched off, the email code before a first
    /// second factor stops applying (<see cref="TwoFactorSettings"/>) and the
    /// security notifications are never sent. Development turns it off in its
    /// own settings file.
    /// </para>
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the base URL of the frontend application,
    /// used to build links embedded in emails (e.g. the password reset page).
    /// </summary>
    public string FrontendBaseUrl { get; set; } = string.Empty;

    /// <summary>
    /// How many wrong codes an address may present in 24 hours at the steps that need no
    /// sign-in (D-110-2, OI-346), each with a count of its own: sign-up, sign-in by code and
    /// recovery by code together; confirming an address; deleting an account from the
    /// public page. The last two count the codes of the last 24 hours. Reached, the
    /// address's codes are refused at that step until the 24 hours have passed; the
    /// password, a provider and "forgot password" stay open. Five guesses per code and a
    /// free new code are no bound on their own: this one survives a new code. Deleting an
    /// account from inside the app reads the public page's count and stops at twice it.
    /// </summary>
    public int MaxWrongCodesPerDay { get; set; } = 20;

    /// <summary>
    /// <see cref="MaxWrongCodesPerDay"/> as enforced: never below one code's five
    /// tries, so a hostile value cannot shut the code door of every address.
    /// </summary>
    public int EffectiveMaxWrongCodesPerDay => Math.Max(5, MaxWrongCodesPerDay);

    /// <summary>
    /// Gets the rate limit window as a TimeSpan.
    /// </summary>
    public TimeSpan RateLimitWindow => TimeSpan.FromSeconds(RateLimitWindowSeconds);

    /// <summary>
    /// Builds an absolute frontend URL from <see cref="FrontendBaseUrl"/>.
    /// </summary>
    /// <param name="pathAndQuery">A root-relative path, including any query string.</param>
    public string BuildFrontendUrl(string pathAndQuery) =>
        $"{FrontendBaseUrl.TrimEnd('/')}{pathAndQuery}";

    /// <summary>
    /// Builds the absolute password reset URL for the given plaintext token.
    /// </summary>
    public string BuildPasswordResetUrl(string resetToken) =>
        BuildTokenUrl("/reset-password", resetToken);

    /// <summary>
    /// Builds the absolute URL that opens an organization invitation, for the given plaintext token.
    /// </summary>
    public string BuildInvitationUrl(string invitationToken) =>
        BuildTokenUrl("/accept-invitation", invitationToken);

    /// <summary>
    /// A link whose token is the whole credential: the token stands after <c>#</c>, the part of an
    /// address that a browser sends to no server and in no Referer.
    /// </summary>
    private string BuildTokenUrl(string path, string token) =>
        BuildFrontendUrl($"{path}#token={Uri.EscapeDataString(token)}");
}
