using Auth.Shared.Http;
using Microsoft.AspNetCore.Http;

namespace Auth_API.Tests.BrowserRequests;

/// <summary>
/// OI-326 B3, T-D1: the one rule both hosts run, row by row of the spec's table (the legitimate
/// browser requests the inventory found, and the ones no legitimate use makes), then rule by rule,
/// each with a case that passes and one that is refused.
/// </summary>
public sealed class BrowserRequestRuleTests
{
    private const string Console = "https://console.example.com";
    private const string Accounts = "https://accounts.example.com";

    /// <summary>A linked public-client app on another site, whose origin the CORS list holds.</summary>
    private const string LinkedApp = "https://app.example.net";

    private const string Elsewhere = "https://elsewhere.example.org";

    private const string Authorize = "/api/v1/Auth/authorize";

    private static readonly HashSet<string> Allowed = new([Console, Accounts, LinkedApp], StringComparer.Ordinal);

    #region The table

    [Theory]
    [InlineData("POST", "/api/v1/Auth/login", Console)]
    [InlineData("GET", "/api/v1/Auth/external-providers", Console)]
    [InlineData("GET", "/api/v1/Applications/console/public-branding", Accounts)]
    [InlineData("POST", "/api/v1/Auth/refresh", Accounts)]
    public void TheConsolesAndTheAccountsAppsRequests_Pass(string method, string path, string origin) =>
        Judge(Request(method, path, mode: "cors", site: "same-site", dest: "empty", origin: origin))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Pass, 5, "allowed-origin"));

    [Theory]
    [InlineData("/api/v1/Auth/account-bar")]
    [InlineData("/api/v1/Platform/branding")]
    [InlineData("/api/v1/Applications/console/public-branding")]
    public void TheAccountBarFramesReads_Pass(string path) =>
        Judge(Request("GET", path, mode: "cors", site: "same-site", dest: "empty", origin: Accounts))
            .Outcome.Should().Be(BrowserRequestOutcome.Pass);

    [Theory]
    [InlineData(Authorize, "cross-site")]
    [InlineData("/api/v1/Auth/authorize/resume", "same-site")]
    [InlineData("/api/v1/Auth/end-session", "cross-site")]
    [InlineData("/privacy", "none")]
    public void ANavigationOfTheWholePage_Passes(string path, string site) =>
        Judge(Request("GET", path, mode: "navigate", site: site, dest: "document"))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Pass, 2, "document"));

    [Theory]
    [InlineData(Authorize + "?prompt=none")]
    [InlineData("/api/v1/Auth/end-session")]
    public void ANavigationInAFrameOfTheSameSite_Passes(string pathAndQuery) =>
        Judge(Request("GET", pathAndQuery, mode: "navigate", site: "same-site", dest: "iframe"))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Pass, 3, "frame-of-the-same-site"));

    [Theory]
    [InlineData("?client_id=app&prompt=none")]
    [InlineData("?prompt=NONE")]
    [InlineData("?prompt=%20none%20")]
    public void ASilentRenewalAnotherSiteFrames_Passes_CountedApart(string query) =>
        Judge(Request("GET", Authorize + query, mode: "navigate", site: "cross-site", dest: "iframe"))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.PassCountedApart, 3, "framed-silent-sign-in"),
                "prompt is read as the authorization handler reads it");

    [Theory]
    [InlineData("POST", "/api/v1/Auth/token")]
    [InlineData("POST", "/api/v1/Auth/revoke")]
    [InlineData("GET", "/.well-known/openid-configuration")]
    public void ALinkedBrowserAppOnAnotherSite_WhoseOriginIsListed_Passes(string method, string path) =>
        Judge(Request(method, path, mode: "cors", site: "cross-site", dest: "empty", origin: LinkedApp))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Pass, 5, "allowed-origin"));

    [Theory]
    [InlineData("no-cors", "image", null)]
    [InlineData("no-cors", "image", Elsewhere)]
    [InlineData("cors", "font", Accounts)]
    [InlineData("cors", "font", "null")]
    public void UploadedImagesAndFonts_Pass_CountedApart(string mode, string dest, string? origin) =>
        Judge(Request("GET", "/uploads/images/logo.png", mode: mode, site: "cross-site", dest: dest, origin: origin), isStatic: true)
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.PassCountedApart, 1, "static"));

    [Theory]
    [InlineData("POST", "/api/v1/Auth/token")]
    [InlineData("GET", "/uploads/images/logo.png")]
    [InlineData("GET", Authorize)]
    public void AServerAMailReaderOrABrowserWithoutFetchMetadata_PassesAsBefore(string method, string path) =>
        Judge(Request(method, path), isStatic: path.StartsWith("/uploads", StringComparison.Ordinal))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Pass, 0, "not-a-browser-request"));

    [Theory]
    [InlineData("GET", "/api/v1/Auth/end-session", "image", null)]
    [InlineData("POST", "/api/v1/Auth/refresh", "empty", Elsewhere)]
    [InlineData("POST", "/api/v1/Auth/logout/cookie", "empty", Elsewhere)]
    public void AnImageANoCorsFetchOrABeacon_ToAnEndpoint_IsRefused(string method, string path, string dest, string? origin) =>
        Judge(Request(method, path, mode: "no-cors", site: "cross-site", dest: dest, origin: origin))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Refuse, 6, "mode-not-allowed"));

    [Theory]
    [InlineData("GET", Authorize)]
    [InlineData("GET", Authorize + "?prompt=login")]
    [InlineData("GET", Authorize + "?prompt=none&prompt=none")]
    [InlineData("GET", Authorize + "?prompt=none%20login")]
    [InlineData("GET", "/api/v1/Auth/end-session")]
    [InlineData("POST", Authorize + "?prompt=none")]
    public void AHiddenFrameFromAnotherSite_ToAnythingButASilentRenewal_IsRefused(string method, string pathAndQuery) =>
        Judge(Request(method, pathAndQuery, mode: "navigate", site: "cross-site", dest: "iframe"))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Refuse, 3, "frame-from-another-site"));

    [Theory]
    [InlineData("/api/v1/Auth/login")]
    [InlineData("/api/v1/auth/passkeys/lookup")]
    [InlineData("/api/v1/Auth/token")]
    public void AFormPostedFromAnOriginNotListed_IsRefused(string path) =>
        Judge(Request("POST", path, mode: "navigate", site: "cross-site", dest: "document", origin: Elsewhere))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Refuse, 2, "form-from-an-origin-not-allowed"),
                "a form is a navigation, not a cors request (F7 review, finding 1)");

    [Theory]
    [InlineData("POST", "/api/v1/Auth/token", "cross-site")]
    [InlineData("POST", "/api/v1/Auth/login", "cross-site")]
    [InlineData("GET", "/api/v1/Auth/account-bar", "same-site")]
    public void AFetchOrAFormFromAnOriginNotListed_IsRefused(string method, string path, string site) =>
        Judge(Request(method, path, mode: "cors", site: site, dest: "empty", origin: Elsewhere))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Refuse, 5, "origin-not-allowed"));

    #endregion

    #region Rule by rule

    [Theory]
    [InlineData("HEAD", "no-cors", "image", null, BrowserRequestOutcome.PassCountedApart, 1)]
    [InlineData("POST", "no-cors", "empty", null, BrowserRequestOutcome.Refuse, 6)]
    [InlineData("POST", "navigate", "document", Elsewhere, BrowserRequestOutcome.Refuse, 2)]
    [InlineData("PUT", "cors", "empty", Console, BrowserRequestOutcome.Pass, 5)]
    public void Rule1_StaticContent_PassesToAGetOrAHeadOnly_AnyOtherMethodIsJudgedByTheOtherRules(
        string method, string mode, string dest, string? origin, BrowserRequestOutcome outcome, int rule) =>
        Judge(Request(method, "/uploads/images/a.png", mode: mode, site: "cross-site", dest: dest, origin: origin), isStatic: true)
            .Should().Match<BrowserRequestVerdict>(verdict => verdict.Outcome == outcome && verdict.Rule == rule);

    [Fact]
    public void Rule1_StaticContent_PassesApart_TheSameRequestElsewhere_IsRefused()
    {
        var image = Request("GET", "/uploads/images/a.png", mode: "no-cors", site: "cross-site", dest: "image");
        Judge(image, isStatic: true).Outcome.Should().Be(BrowserRequestOutcome.PassCountedApart);
        Judge(image, isStatic: false).Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Refuse, 6, "mode-not-allowed"));
    }

    [Fact]
    public void Rule2_ADocument_Passes_AnEmbed_IsRefusedByRule4()
    {
        Judge(Request("GET", "/api/v1/Auth/end-session", mode: "navigate", site: "cross-site", dest: "document"))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Pass, 2, "document"));
        Judge(Request("GET", "/api/v1/Auth/login", mode: "navigate", site: "cross-site", dest: "embed"))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Refuse, 4, "navigation-to-another-destination"));
    }

    [Theory]
    [InlineData("POST", "cross-site", Elsewhere, BrowserRequestOutcome.Refuse)]
    [InlineData("POST", "cross-site", null, BrowserRequestOutcome.Refuse)]
    [InlineData("PUT", "same-site", "null", BrowserRequestOutcome.Refuse)]
    [InlineData("POST", "same-site", Console, BrowserRequestOutcome.Pass)]
    [InlineData("POST", "cross-site", "https://auth.example.com", BrowserRequestOutcome.Pass)]
    [InlineData("POST", "same-origin", null, BrowserRequestOutcome.Pass)]
    [InlineData("GET", "cross-site", null, BrowserRequestOutcome.Pass)]
    [InlineData("HEAD", "none", null, BrowserRequestOutcome.Pass)]
    public void Rule2_ANavigationOtherThanAGetOrAHead_PassesOnlyFromTheSameOriginOrAnAllowedOne(
        string method, string site, string? origin, BrowserRequestOutcome outcome) =>
        Judge(Request(method, "/api/v1/Auth/login", mode: "navigate", site: site, dest: "document", origin: origin))
            .Should().Match<BrowserRequestVerdict>(verdict => verdict.Outcome == outcome && verdict.Rule == 2);

    [Theory]
    [InlineData("navigate", "cross-site", "/api/v1/Auth/authorize", BrowserRequestOutcome.Pass, "document")]
    [InlineData("nested-navigate", "same-site", "/api/v1/Auth/end-session", BrowserRequestOutcome.Pass, "frame-of-the-same-site")]
    [InlineData("nested-navigate", "cross-site", "/api/v1/Auth/end-session", BrowserRequestOutcome.Refuse, "frame-from-another-site")]
    [InlineData("nested-navigate", "cross-site", "/api/v1/Auth/authorize?prompt=none", BrowserRequestOutcome.PassCountedApart, "framed-silent-sign-in")]
    public void OlderChromium_WithoutSecFetchDest_IsJudgedAsTheDestinationItMeant(
        string mode, string site, string pathAndQuery, BrowserRequestOutcome outcome, string reason) =>
        Judge(Request("GET", pathAndQuery, mode: mode, site: site))
            .Should().Match<BrowserRequestVerdict>(verdict => verdict.Outcome == outcome && verdict.Reason == reason,
                "Chromium 76 to 79 sent no Sec-Fetch-Dest, and nested-navigate for a frame");

    [Theory]
    [InlineData("same-origin", "iframe", BrowserRequestOutcome.Pass)]
    [InlineData("same-site", "frame", BrowserRequestOutcome.Pass)]
    [InlineData("cross-site", "frame", BrowserRequestOutcome.Refuse)]
    [InlineData("none", "iframe", BrowserRequestOutcome.Refuse)]
    public void Rule3_AFrame_PassesFromTheSameSite_AndIsRefusedFromAnother(string site, string dest, BrowserRequestOutcome outcome) =>
        Judge(Request("GET", "/api/v1/Auth/end-session", mode: "navigate", site: site, dest: dest))
            .Should().Match<BrowserRequestVerdict>(verdict => verdict.Outcome == outcome && verdict.Rule == 3);

    [Theory]
    [InlineData("object")]
    [InlineData("fencedframe")]
    [InlineData("embed")]
    public void Rule4_ANavigationToAnyOtherDestination_IsRefused(string dest) =>
        Judge(Request("GET", "/api/v1/Auth/end-session", mode: "navigate", site: "same-site", dest: dest))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Refuse, 4, "navigation-to-another-destination"));

    [Theory]
    [InlineData("cors", "same-origin", null, BrowserRequestOutcome.Pass, "same-origin")]
    [InlineData("same-origin", "same-origin", null, BrowserRequestOutcome.Pass, "same-origin")]
    [InlineData("cors", "same-site", Console, BrowserRequestOutcome.Pass, "allowed-origin")]
    [InlineData("cors", "same-site", "null", BrowserRequestOutcome.Refuse, "origin-not-allowed")]
    [InlineData("cors", "cross-site", null, BrowserRequestOutcome.Refuse, "origin-not-allowed")]
    [InlineData("cors", "cross-site", Elsewhere, BrowserRequestOutcome.Refuse, "origin-not-allowed")]
    public void Rule5_ACorsRequest_PassesFromItsOwnOriginOrAnAllowedOne(
        string mode, string site, string? origin, BrowserRequestOutcome outcome, string reason) =>
        Judge(Request("POST", "/api/v1/Auth/login", mode: mode, site: site, dest: "empty", origin: origin))
            .Should().Be(new BrowserRequestVerdict(outcome, 5, reason));

    [Theory]
    [InlineData("no-cors", "same-site", Console)]
    [InlineData("websocket", "same-site", Console)]
    [InlineData("a-mode-of-tomorrow", "same-site", null)]
    [InlineData(null, "cross-site", null)]
    public void Rule6_AnyOtherMode_IsRefused_EvenFromAnAllowedOrigin(string? mode, string site, string? origin) =>
        Judge(Request("GET", "/api/v1/Auth/end-session", mode: mode, site: site, dest: "empty", origin: origin))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Refuse, 6, "mode-not-allowed"));

    [Theory]
    [InlineData(Console, BrowserRequestOutcome.Pass, "allowed-origin-without-mode")]
    [InlineData("https://auth.example.com", BrowserRequestOutcome.Pass, "allowed-origin-without-mode")]
    [InlineData("https://AUTH.example.com/", BrowserRequestOutcome.Pass, "allowed-origin-without-mode")]
    [InlineData(Elsewhere, BrowserRequestOutcome.Refuse, "origin-not-allowed-without-mode")]
    [InlineData("null", BrowserRequestOutcome.Refuse, "opaque-origin")]
    public void Rule7_AnOriginWithoutFetchMetadata_PassesWhenAllowedOrItsOwn(string origin, BrowserRequestOutcome outcome, string reason) =>
        Judge(Request("POST", "/api/v1/Auth/login", origin: origin))
            .Should().Be(new BrowserRequestVerdict(outcome, 7, reason));

    [Fact]
    public void ADestinationAlone_IsNotABrowsersRequest() =>
        Judge(Request("GET", "/api/v1/Auth/end-session", dest: "image"))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Pass, 0, "not-a-browser-request"));

    #endregion

    #region The route

    [Theory]
    [InlineData("GET", "/api/v1/Auth/authorize", BrowserRequestRoute.Authorize)]
    [InlineData("GET", "/api/v2/auth/AUTHORIZE/", BrowserRequestRoute.Authorize)]
    [InlineData("POST", "/api/v1/Auth/authorize", BrowserRequestRoute.Other)]
    [InlineData("GET", "/api/v1/Auth/authorize/resume", BrowserRequestRoute.Other)]
    [InlineData("GET", "/api/v1/Users/authorize", BrowserRequestRoute.Other)]
    public void TheRoute_IsTheAuthorizationEndpoint_OnlyForGetAuthorize(string method, string path, BrowserRequestRoute route) =>
        BrowserRequestRule.RouteOf(Request(method, path), isStatic: false).Should().Be(route);

    [Fact]
    public void TheRoute_IsStatic_WhenItsHostSaysSo() =>
        BrowserRequestRule.RouteOf(Request("GET", "/api/v1/Auth/authorize"), isStatic: true).Should().Be(BrowserRequestRoute.Static);

    #endregion

    private static BrowserRequestVerdict Judge(HttpRequest request, bool isStatic = false) =>
        BrowserRequestRule.Judge(request, BrowserRequestRule.RouteOf(request, isStatic), Allowed.Contains);

    private static HttpRequest Request(
        string method,
        string pathAndQuery,
        string? mode = null,
        string? site = null,
        string? dest = null,
        string? origin = null)
    {
        var context = new DefaultHttpContext();
        var request = context.Request;
        request.Method = method;
        request.Scheme = "https";
        request.Host = new HostString("auth.example.com");
        var query = pathAndQuery.IndexOf('?', StringComparison.Ordinal);
        request.Path = query < 0 ? pathAndQuery : pathAndQuery[..query];
        request.QueryString = query < 0 ? QueryString.Empty : new QueryString(pathAndQuery[query..]);
        Set(BrowserRequestRule.ModeHeader, mode);
        Set(BrowserRequestRule.SiteHeader, site);
        Set(BrowserRequestRule.DestHeader, dest);
        Set("Origin", origin);
        return request;

        void Set(string name, string? value)
        {
            if (value is not null)
            {
                request.Headers[name] = value;
            }
        }
    }
}
