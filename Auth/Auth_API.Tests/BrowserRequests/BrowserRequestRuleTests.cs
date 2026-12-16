using Auth.Shared.Http;
using Microsoft.AspNetCore.Http;

namespace Auth_API.Tests.BrowserRequests;

/// <summary>
/// OI-326 B3, T-D1: the one rule both hosts run, row by row of the spec's table (the legitimate
/// browser requests the inventory found, and the ones no legitimate use makes), then rule by rule,
/// each with a case that passes and one that is refused. The endpoints people are sent to from
/// other sites are the gateway's list (<see cref="CrossSiteNavigationTargets"/>), which a guard
/// keeps equal to the API's marked endpoints.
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
    [InlineData("/api/v1/Auth/authorize/resume", "same-site")]
    [InlineData("/api/v1/Auth/end-session", "same-site")]
    [InlineData("/api/v1/invitations/token-from-a-mail", "none")]
    [InlineData("/privacy", "none")]
    public void ANavigationOfTheWholePage_FromTheSameSiteOrTheAddressBar_PassesAsBefore(string path, string site) =>
        Judge(Request("GET", path, mode: "navigate", site: site, dest: "document"))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Pass, 2, "document"),
                "a navigation whose site is same-site or none is left as it was (row 475 (d))");

    [Theory]
    [InlineData(Authorize + "?client_id=app&response_type=code")]
    [InlineData("/api/v1/Auth/authorize/resume")]
    [InlineData("/api/v1/Auth/end-session?client_id=app")]
    [InlineData("/privacy")]
    [InlineData("/privacy/ar")]
    [InlineData("/privacy/v3/ar")]
    [InlineData("/.well-known/openid-configuration")]
    [InlineData("/.well-known/jwks.json")]
    [InlineData("/.well-known/public-key.pem")]
    [InlineData("/health")]
    [InlineData("/ready")]
    public void ANavigationFromAnotherSite_ToAnEndpointPeopleAreSentToFromThere_PassesCountedApart(string pathAndQuery) =>
        Judge(Request("GET", pathAndQuery, mode: "navigate", site: "cross-site", dest: "document"))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.PassCountedApart, 2, "cross-site-navigation"),
                "a linked app on another site sends people there (row 475 (d)), counted apart ((b))");

    [Theory]
    [InlineData("/api/v1/invitations/token-from-a-mail")]
    [InlineData("/api/v1/Auth/login")]
    [InlineData("/api/v1/Auth/account-bar")]
    [InlineData("/api/v1/Auth/end-session/server")]
    [InlineData("/api/v1/Auth/authorize/resume/more")]
    [InlineData("/privacy/v3/ar/more")]
    [InlineData("/")]
    public void ANavigationFromAnotherSite_ToAnyOtherEndpoint_IsRefused(string path) =>
        Judge(Request("GET", path, mode: "navigate", site: "cross-site", dest: "document"))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Refuse, 2, "navigation-from-another-site"),
                "nobody is sent there from another site (row 475 (d))");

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
    [InlineData("/api/v1/Auth/end-session?client_id=app&post_logout_redirect_uri=https%3A%2F%2Fapp.example.net%2Fbye", "iframe")]
    [InlineData("/api/v2/auth/END-SESSION/", "frame")]
    public void ASignOutAnotherSiteFrames_Passes_CountedApart(string pathAndQuery, string dest) =>
        Judge(Request("GET", pathAndQuery, mode: "navigate", site: "cross-site", dest: dest))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.PassCountedApart, 3, "framed-sign-out"),
                "a linked page another site frames signs out there (row 478)");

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
    [InlineData("POST", Authorize + "?prompt=none")]
    [InlineData("POST", "/api/v1/Auth/end-session")]
    [InlineData("GET", "/api/v1/Auth/end-session/server")]
    [InlineData("GET", "/privacy")]
    public void AHiddenFrameFromAnotherSite_ToAnythingButASilentRenewalOrASignOut_IsRefused(string method, string pathAndQuery) =>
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
    [InlineData("/api/v1/Auth/login")]
    [InlineData(Authorize)]
    public void AFormPostedFromAnotherSite_EvenFromAnOriginListed_IsRefused(string path) =>
        Judge(Request("POST", path, mode: "navigate", site: "cross-site", dest: "document", origin: LinkedApp))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Refuse, 2, "navigation-from-another-site"),
                "people are sent from other sites to GETs only (row 475 (d))");

    [Theory]
    [InlineData("POST", "/api/v1/Auth/token", "cross-site")]
    [InlineData("POST", "/api/v1/Auth/login", "cross-site")]
    [InlineData("GET", "/api/v1/Auth/account-bar", "same-site")]
    public void AFetchOrAFormFromAnOriginNotListed_IsRefused(string method, string path, string site) =>
        Judge(Request(method, path, mode: "cors", site: site, dest: "empty", origin: Elsewhere))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Refuse, 5, "origin-not-allowed"));

    [Theory]
    [InlineData("prefetch")]
    [InlineData("prefetch;prerender")]
    [InlineData("prefetch;anonymous-client-ip")]
    [InlineData(" prefetch ; prerender ")]
    [InlineData("prefetch, prerender")]
    public void APrefetch_IsRefused_ToAnEndpointPeopleAreSentTo_AsToAnyOther(string purpose)
    {
        Judge(Request("GET", Authorize, mode: "navigate", site: "cross-site", dest: "document", purpose: purpose))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Refuse, 2, "prefetch"),
                "a browser that is refused a prefetch makes the navigation itself (row 475 (c))");
        Judge(Request("GET", "/privacy", mode: "navigate", site: "none", dest: "document", purpose: purpose))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Refuse, 2, "prefetch"));
    }

    [Theory]
    [InlineData("prerender")]
    [InlineData("anonymous-client-ip")]
    [InlineData("prefetchx")]
    [InlineData("PREFETCH")]
    [InlineData("prerender, prefetch")]
    public void ASecPurposeWhoseFirstItemIsNotTheTokenPrefetch_IsNotAPrefetch(string purpose) =>
        Judge(Request("GET", Authorize, mode: "navigate", site: "cross-site", dest: "document", purpose: purpose))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.PassCountedApart, 2, "cross-site-navigation"),
                "a structured field's token is case-sensitive, and only its first item says prefetch");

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

    [Theory]
    [InlineData("GET", "no-cors", "image", null, "/favicon.ico")]
    [InlineData("GET", "websocket", "websocket", null, "/api/v1/hubs/notifications")]
    [InlineData("GET", "navigate", "object", null, "/api/v1/Auth/login")]
    [InlineData("GET", "navigate", "iframe", null, "/api/v1/Auth/login")]
    [InlineData("GET", "nested-navigate", null, null, "/api/v1/Auth/end-session")]
    [InlineData("POST", "navigate", "document", null, "/api/v1/Auth/login")]
    [InlineData("POST", "cors", "empty", null, "/api/v1/Auth/login")]
    [InlineData("POST", "same-origin", "empty", Elsewhere, "/api/v1/Auth/login")]
    [InlineData("GET", null, null, null, "/api/v1/Auth/end-session")]
    public void Rule1_ARequestTheBrowserSaysIsSameOrigin_PassesInEveryModeAndDestination(
        string method, string? mode, string? dest, string? origin, string path) =>
        Judge(Request(method, path, mode: mode, site: "same-origin", dest: dest, origin: origin))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Pass, 1, "same-origin"),
                "only a page on this very origin makes the browser say so (row 479)");

    [Fact]
    public void Rule1_SameOrigin_IsAskedAfterStaticContent_AndBeforeAPrefetch()
    {
        Judge(Request("GET", "/uploads/images/a.png", mode: "no-cors", site: "same-origin", dest: "image"), isStatic: true)
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.PassCountedApart, 1, "static"));
        Judge(Request("GET", "/privacy", mode: "navigate", site: "same-origin", dest: "document", purpose: "prefetch"))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Pass, 1, "same-origin"));
    }

    [Fact]
    public void Rule2_ADocument_Passes_AnEmbed_IsRefusedByRule4()
    {
        Judge(Request("GET", "/api/v1/Auth/end-session", mode: "navigate", site: "same-site", dest: "document"))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Pass, 2, "document"));
        Judge(Request("GET", "/api/v1/Auth/login", mode: "navigate", site: "cross-site", dest: "embed"))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Refuse, 4, "navigation-to-another-destination"));
    }

    [Theory]
    [InlineData("POST", "cross-site", Elsewhere, BrowserRequestOutcome.Refuse)]
    [InlineData("POST", "cross-site", null, BrowserRequestOutcome.Refuse)]
    [InlineData("PUT", "same-site", "null", BrowserRequestOutcome.Refuse)]
    [InlineData("POST", "same-site", Console, BrowserRequestOutcome.Pass)]
    [InlineData("POST", "same-site", "https://auth.example.com", BrowserRequestOutcome.Pass)]
    [InlineData("POST", "cross-site", LinkedApp, BrowserRequestOutcome.Refuse)]
    [InlineData("GET", "same-site", null, BrowserRequestOutcome.Pass)]
    [InlineData("HEAD", "none", null, BrowserRequestOutcome.Pass)]
    public void Rule2_ANavigationOtherThanAGetOrAHead_PassesOnlyFromTheSameSite_FromItsOwnOrAnAllowedOrigin(
        string method, string site, string? origin, BrowserRequestOutcome outcome) =>
        Judge(Request(method, "/api/v1/Auth/login", mode: "navigate", site: site, dest: "document", origin: origin))
            .Should().Match<BrowserRequestVerdict>(verdict => verdict.Outcome == outcome && verdict.Rule == 2);

    [Fact]
    public void Rule2_TheTargetList_IsAskedOnlyForANavigationFromAnotherSite()
    {
        var asked = 0;
        BrowserRequestVerdict JudgeCounting(HttpRequest request) =>
            BrowserRequestRule.Judge(request, BrowserRequestRule.RouteOf(request, isStatic: false), () => ++asked > 0, Allowed.Contains);

        JudgeCounting(Request("GET", "/api/v1/Auth/login", mode: "navigate", site: "same-site", dest: "document"));
        JudgeCounting(Request("GET", "/api/v1/Auth/login", mode: "navigate", site: "none", dest: "document"));
        JudgeCounting(Request("GET", "/api/v1/Auth/login", mode: "navigate", site: "cross-site", dest: "iframe"));
        JudgeCounting(Request("GET", "/api/v1/Auth/login", mode: "navigate", site: "cross-site", dest: "document", purpose: "prefetch"));
        JudgeCounting(Request("POST", "/api/v1/Auth/login", mode: "navigate", site: "cross-site", dest: "document", origin: Elsewhere));
        JudgeCounting(Request("POST", "/api/v1/Auth/login", mode: "cors", site: "cross-site", dest: "empty", origin: LinkedApp));
        asked.Should().Be(0);

        JudgeCounting(Request("GET", "/api/v1/Auth/login", mode: "navigate", site: "cross-site", dest: "document"))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.PassCountedApart, 2, "cross-site-navigation"));
        asked.Should().Be(1);
    }

    [Theory]
    [InlineData("navigate", "cross-site", "/api/v1/Auth/authorize", BrowserRequestOutcome.PassCountedApart, "cross-site-navigation")]
    [InlineData("navigate", "cross-site", "/api/v1/Auth/login", BrowserRequestOutcome.Refuse, "navigation-from-another-site")]
    [InlineData("nested-navigate", "same-site", "/api/v1/Auth/end-session", BrowserRequestOutcome.Pass, "frame-of-the-same-site")]
    [InlineData("nested-navigate", "cross-site", "/api/v1/Auth/authorize", BrowserRequestOutcome.Refuse, "frame-from-another-site")]
    [InlineData("nested-navigate", "cross-site", "/api/v1/Auth/authorize?prompt=none", BrowserRequestOutcome.PassCountedApart, "framed-silent-sign-in")]
    [InlineData("nested-navigate", "cross-site", "/api/v1/Auth/end-session", BrowserRequestOutcome.PassCountedApart, "framed-sign-out")]
    public void OlderChromium_WithoutSecFetchDest_IsJudgedAsTheDestinationItMeant(
        string mode, string site, string pathAndQuery, BrowserRequestOutcome outcome, string reason) =>
        Judge(Request("GET", pathAndQuery, mode: mode, site: site))
            .Should().Match<BrowserRequestVerdict>(verdict => verdict.Outcome == outcome && verdict.Reason == reason,
                "Chromium 76 to 79 sent no Sec-Fetch-Dest, and nested-navigate for a frame");

    [Theory]
    [InlineData("same-site", "frame", BrowserRequestOutcome.Pass)]
    [InlineData("same-site", "iframe", BrowserRequestOutcome.Pass)]
    [InlineData("cross-site", "frame", BrowserRequestOutcome.Refuse)]
    [InlineData("none", "iframe", BrowserRequestOutcome.Refuse)]
    public void Rule3_AFrame_PassesFromTheSameSite_AndIsRefusedFromAnother(string site, string dest, BrowserRequestOutcome outcome) =>
        Judge(Request("GET", "/api/v1/Auth/account-bar", mode: "navigate", site: site, dest: dest))
            .Should().Match<BrowserRequestVerdict>(verdict => verdict.Outcome == outcome && verdict.Rule == 3);

    [Theory]
    [InlineData("object")]
    [InlineData("fencedframe")]
    [InlineData("embed")]
    public void Rule4_ANavigationToAnyOtherDestination_IsRefused(string dest) =>
        Judge(Request("GET", "/api/v1/Auth/end-session", mode: "navigate", site: "same-site", dest: dest))
            .Should().Be(new BrowserRequestVerdict(BrowserRequestOutcome.Refuse, 4, "navigation-to-another-destination"));

    [Theory]
    [InlineData("cors", "same-site", Console, BrowserRequestOutcome.Pass, "allowed-origin")]
    [InlineData("same-origin", "cross-site", LinkedApp, BrowserRequestOutcome.Pass, "allowed-origin")]
    [InlineData("cors", "same-site", "null", BrowserRequestOutcome.Refuse, "origin-not-allowed")]
    [InlineData("cors", "cross-site", null, BrowserRequestOutcome.Refuse, "origin-not-allowed")]
    [InlineData("cors", "cross-site", Elsewhere, BrowserRequestOutcome.Refuse, "origin-not-allowed")]
    public void Rule5_ACorsRequest_PassesFromAnAllowedOrigin(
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

    #region The route and the targets

    [Theory]
    [InlineData("GET", "/api/v1/Auth/authorize", BrowserRequestRoute.Authorize)]
    [InlineData("GET", "/api/v2/auth/AUTHORIZE/", BrowserRequestRoute.Authorize)]
    [InlineData("POST", "/api/v1/Auth/authorize", BrowserRequestRoute.Other)]
    [InlineData("GET", "/api/v1/Auth/authorize/resume", BrowserRequestRoute.Other)]
    [InlineData("GET", "/api/v1/Users/authorize", BrowserRequestRoute.Other)]
    [InlineData("GET", "/api/v1/Auth/end-session", BrowserRequestRoute.EndSession)]
    [InlineData("GET", "/api/v2/auth/END-SESSION/", BrowserRequestRoute.EndSession)]
    [InlineData("POST", "/api/v1/Auth/end-session", BrowserRequestRoute.Other)]
    [InlineData("GET", "/api/v1/Auth/end-session/server", BrowserRequestRoute.Other)]
    public void TheRoute_IsTheAuthorizationEndpointOrTheSignOut_OnlyForTheirGets(string method, string path, BrowserRequestRoute route) =>
        BrowserRequestRule.RouteOf(Request(method, path), isStatic: false).Should().Be(route);

    [Fact]
    public void TheRoute_IsStatic_WhenItsHostSaysSo() =>
        BrowserRequestRule.RouteOf(Request("GET", "/api/v1/Auth/authorize"), isStatic: true).Should().Be(BrowserRequestRoute.Static);

    [Theory]
    [InlineData("GET", "/api/v1/Auth/authorize", true)]
    [InlineData("GET", "/API/V12/AUTH/AUTHORIZE/", true)]
    [InlineData("GET", "/api/v1/auth/authorize/resume", true)]
    [InlineData("GET", "/api/v1/auth/end-session", true)]
    [InlineData("GET", "/privacy/", true)]
    [InlineData("GET", "/privacy/fa", true)]
    [InlineData("GET", "/privacy/v1/fa", true)]
    [InlineData("GET", "/.well-known/jwks.json", true)]
    [InlineData("GET", "/ready", true)]
    [InlineData("HEAD", "/privacy", false)]
    [InlineData("POST", "/api/v1/auth/end-session", false)]
    [InlineData("GET", "/api/v1/auth/end-session/server", false)]
    [InlineData("GET", "/api/v1/auth", false)]
    [InlineData("GET", "/privacy//", false)]
    [InlineData("GET", "/privacy/a/b", false)]
    [InlineData("GET", "/.well-known/jwks.json.bak", false)]
    [InlineData("GET", "/healthz", false)]
    [InlineData("GET", "/x/health", false)]
    public void TheTargets_AreTheGetsOfTheirTemplates_WholePathOnly(string method, string path, bool contains) =>
        CrossSiteNavigationTargets.Contains(Request(method, path)).Should().Be(contains);

    #endregion

    private static BrowserRequestVerdict Judge(HttpRequest request, bool isStatic = false) =>
        BrowserRequestRule.Judge(
            request,
            BrowserRequestRule.RouteOf(request, isStatic),
            () => CrossSiteNavigationTargets.Contains(request),
            Allowed.Contains);

    private static HttpRequest Request(
        string method,
        string pathAndQuery,
        string? mode = null,
        string? site = null,
        string? dest = null,
        string? origin = null,
        string? purpose = null)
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
        Set(BrowserRequestRule.PurposeHeader, purpose);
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
