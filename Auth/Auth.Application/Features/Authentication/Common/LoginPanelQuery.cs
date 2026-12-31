using AppEntity = Auth.Domain.Entities.Application;

namespace Auth.Application.Features.Authentication.Common;

/// <summary>
/// The word on an accounts page for an application that hides the panel of its sign-in pages
/// (OI-348), so a browser's first visit draws one column from its first frame, before the
/// application's public branding arrives.
/// </summary>
/// <remarks>
/// A display hint: the branding still decides when it comes. An application that shows its panel
/// adds nothing, so its addresses stay as they were. Never appended to the resume URL, whose
/// parameters the accounts app fixes, nor to a relying party's address. The accounts app reads the
/// word in <c>capture-login-panel.ts</c>, and a test there holds its words to these.
/// </remarks>
public static class LoginPanelQuery
{
    /// <summary>The parameter's name.</summary>
    public const string QueryName = "login_panel";

    /// <summary>No panel; the platform's logo stands in the page's corner.</summary>
    public const string Hidden = "hidden";

    /// <summary>No panel, and no platform logo.</summary>
    public const string HiddenWithoutLogo = "hidden_no_logo";

    /// <summary>
    /// <paramref name="url"/> with the word when <paramref name="application"/> hides its panel;
    /// unchanged when it shows it, or when the page names no application.
    /// </summary>
    public static string AppendTo(string url, AppEntity? application) =>
        application is { LoginPanelShown: false }
            ? RelyingPartyRedirect.AppendQuery(
                url, QueryName, application.LoginPlatformLogoShown ? Hidden : HiddenWithoutLogo)
            : url;
}
