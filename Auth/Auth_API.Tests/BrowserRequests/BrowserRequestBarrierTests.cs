using System.Reflection;
using System.Text.Json;
using System.Threading.RateLimiting;
using System.Xml.Linq;
using Auth.Domain.Errors;
using Auth.Shared.Http;
using Auth.Shared.Http.ErrorContract;
using Auth.Shared.RateLimiting;
using Auth_API.Common.Errors;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.BrowserRequests;

/// <summary>
/// OI-326 B3: the barrier's middleware as both hosts run it. A refusal goes no further, is answered
/// by the host and leaves one line (T-D7); a request let through apart is marked for its own
/// partition, which the gateway's partitioners build (T-D5); the gateway's refusal is the API's
/// catalog code at its status, published with its seven sentences (T-D6).
/// </summary>
public sealed class BrowserRequestBarrierTests
{
    private const string Console = "https://console.example.com";
    private const string Elsewhere = "https://elsewhere.example.org";
    private const string Network = "2001:db8:5:1::/64";

    #region Refused

    [Fact]
    public async Task ARefusedRequest_GoesNoFurther_IsAnsweredByTheHost_AndLeavesOneLine()
    {
        var run = new Run();
        var context = Request("GET", "/api/v1/Auth/end-session?id_token_hint=SECRET-HINT&state=s", mode: "no-cors", site: "cross-site", dest: "image");

        await run.Middleware().InvokeAsync(context);

        run.ReachedNext.Should().BeFalse("nothing after the barrier sees a refused request");
        run.Refused.Should().Be(1);
        context.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        context.Items[ProblemItems.Code].Should().Be(BrowserRequestErrors.ContextNotAllowed.Code);

        var line = run.Logger.Entries.Should().ContainSingle().Subject;
        line.Level.Should().Be(LogLevel.Warning, "the level of the limiter's refusal line");
        line.Message.Should().Be(
            $"Browser request refused GET /api/v1/Auth/end-session: rule 6 (mode-not-allowed), mode no-cors, site cross-site, dest image, origin none, client {Network}");
        line.Message.Should().NotContain("SECRET").And.NotContain("?");
        line.Values.Should().NotContain(value => value.Contains("SECRET", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheLine_NamesTheOriginsSchemeAndHostOnly_AndNoTextTheClientWrote()
    {
        var run = new Run();
        var context = Request("POST", "/api/v1/Auth/login", mode: "cors", site: "cross-site", dest: "<script>x</script>",
            origin: "https://someone:secret@elsewhere.example.org:8443");

        await run.Middleware().InvokeAsync(context);

        var line = run.Logger.Entries.Should().ContainSingle().Subject.Message;
        line.Should().Contain("rule 5 (origin-not-allowed)")
            .And.Contain("dest other")
            .And.Contain("origin https://elsewhere.example.org,")
            .And.NotContain("someone").And.NotContain("secret").And.NotContain("8443").And.NotContain("<script>");
    }

    [Fact]
    public async Task TheLine_WritesTheMethodAsAToken_AndThePathWithoutInvisibleCharacters()
    {
        var run = new Run();
        var context = Request("GET", "/x", mode: "no-cors", site: "cross-site", dest: "image");
        context.Request.Method = "GE<T>";
        context.Request.Path = "/a\u202Eb\u2028c\u2029d\u200Be\u0007f";

        await run.Middleware().InvokeAsync(context);

        run.Logger.Entries.Should().ContainSingle().Subject.Message
            .Should().StartWith("Browser request refused other /a?b?c?d?e?f: rule 6 (mode-not-allowed)",
                "a method is a token, and format, separator and control characters never reach the line");
    }

    [Theory]
    [InlineData("GET2", "no-cors", "cross-site", "image", "other", "no-cors", "cross-site", "image")]
    [InlineData("GE T", "no-cors", "cross-site", "image", "other", "no-cors", "cross-site", "image")]
    [InlineData("GET", "no-cors2", "cross site", "image 1", "GET", "other", "other", "other")]
    public async Task TheLine_WritesAMethodOrAFetchMetadataValue_WithADigitOrASpace_AsOther(
        string method, string mode, string site, string dest, string loggedMethod, string loggedMode, string loggedSite, string loggedDest)
    {
        var run = new Run();
        var context = Request("GET", "/api/v1/Auth/end-session", mode: mode, site: site, dest: dest);
        context.Request.Method = method;

        await run.Middleware().InvokeAsync(context);

        run.Logger.Entries.Should().ContainSingle().Subject.Message.Should().StartWith(
            $"Browser request refused {loggedMethod} /api/v1/Auth/end-session: rule 6 (mode-not-allowed), mode {loggedMode}, site {loggedSite}, dest {loggedDest},",
            "a token is letters and dashes only (review round 2, R2-20)");
    }

    [Fact]
    public async Task TheLine_WritesAnOriginThatIsNotAscii_AsInvalid()
    {
        var run = new Run();
        await run.Middleware().InvokeAsync(Request("POST", "/api/v1/Auth/login", mode: "cors", site: "cross-site", dest: "empty",
            origin: "https://bücher.example"));

        run.Logger.Entries.Should().ContainSingle().Subject.Message.Should().Contain("origin invalid,");
    }

    [Fact]
    public async Task TheLine_CutsALongPath_AndWritesNoControlCharacter()
    {
        var run = new Run();
        var context = Request("GET", "/x" + new string('a', 300), mode: "no-cors", site: "cross-site", dest: "image");
        context.Request.Path = "/line\nbreak" + new string('a', 300);

        await run.Middleware().InvokeAsync(context);

        var line = run.Logger.Entries.Should().ContainSingle().Subject.Message;
        line.Should().NotContain("\n").And.Contain("/line?break").And.Contain("…:");
        line.Length.Should().BeLessThan(330, "the path is cut at 128 characters");
    }

    #endregion

    #region Let through

    [Theory]
    [InlineData("/uploads/images/logo.png", "no-cors", "cross-site", "image", true, false, "static")]
    [InlineData("/api/v1/Auth/authorize?prompt=none", "navigate", "cross-site", "iframe", false, false, "framed-silent-sign-in")]
    [InlineData("/api/v1/Auth/end-session", "navigate", "cross-site", "iframe", false, false, "framed-sign-out")]
    [InlineData("/api/v1/Auth/end-session", "navigate", "cross-site", "document", false, true, "cross-site-navigation")]
    public async Task ARequestCountedApart_GoesOn_MarkedForItsOwnPartition(
        string pathAndQuery, string mode, string site, string dest, bool isStatic, bool isNavigable, string partition)
    {
        var run = new Run();
        var context = Request("GET", pathAndQuery, mode: mode, site: site, dest: dest);

        await run.Middleware(isStatic, isNavigable).InvokeAsync(context);

        run.ReachedNext.Should().BeTrue();
        BrowserRequestBarrier.CountedApart(context).Should().Be(partition);
        BrowserRequestBarrier.PartitionPrefix("v7:", context).Should().Be($"v7:{partition}:");
        run.Logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task ANavigationFromAnotherSite_IsJudgedByWhatTheHostMarks_AskedOnceAndOnlyForIt()
    {
        var unmarked = new Run();
        await unmarked.Middleware(isNavigable: false).InvokeAsync(Request("GET", "/api/v1/Auth/external-providers", mode: "navigate", site: "cross-site", dest: "document"));
        unmarked.Refused.Should().Be(1, "the host marks no such endpoint (row 475 (d))");
        unmarked.NavigableAsked.Should().Be(1);
        unmarked.Logger.Entries.Should().ContainSingle().Subject.Message.Should().Contain("rule 2 (navigation-from-another-site)");

        var marked = new Run();
        await marked.Middleware(isNavigable: true).InvokeAsync(Request("GET", "/api/v1/Auth/external-providers", mode: "navigate", site: "same-site", dest: "document"));
        await marked.Middleware(isNavigable: true).InvokeAsync(Request("GET", "/api/v1/Auth/external-providers", mode: "navigate", site: "none", dest: "document"));
        await marked.Middleware(isNavigable: true).InvokeAsync(Request("POST", "/api/v1/Auth/login", mode: "cors", site: "cross-site", dest: "empty", origin: Console));
        marked.NavigableAsked.Should().Be(0, "only a navigation from another site asks");
        marked.Refused.Should().Be(0);
    }

    [Fact]
    public async Task ARequestThatIsNotABrowsers_GoesOn_Unmarked_WithoutAskingCors()
    {
        var run = new Run();
        var context = Request("GET", "/uploads/images/logo.png");

        await run.Middleware(isStatic: true).InvokeAsync(context);

        run.ReachedNext.Should().BeTrue();
        BrowserRequestBarrier.CountedApart(context).Should().BeNull("it is counted as before");
        BrowserRequestBarrier.PartitionPrefix("v7:", context).Should().Be("v7:");
        run.Cors.Asked.Should().Be(0);
    }

    [Fact]
    public async Task Cors_IsNotAskedForStaticContent_EvenWithAnOrigin()
    {
        var run = new Run();
        await run.Middleware(isStatic: true).InvokeAsync(Request("GET", "/uploads/images/fonts/a.woff2", mode: "cors", site: "cross-site", dest: "font", origin: "null"));

        run.Cors.Asked.Should().Be(0, "static content passes whatever its origin");
        run.ReachedNext.Should().BeTrue();
    }

    [Fact]
    public async Task Cors_IsAsked_ForAWriteToStaticContent_WhichTheOtherRulesJudge()
    {
        var run = new Run();
        await run.Middleware(isStatic: true).InvokeAsync(Request("PUT", "/uploads/images/a.png", mode: "cors", site: "cross-site", dest: "empty", origin: Elsewhere));

        run.Cors.Asked.Should().Be(1);
        run.Refused.Should().Be(1, "only a read of static content passes whatever its origin");
    }

    [Fact]
    public async Task Cors_IsAskedOnlyForARequestThatNamesAnOrigin()
    {
        var run = new Run();

        await run.Middleware().InvokeAsync(Request("GET", "/api/v1/Auth/authorize", mode: "navigate", site: "same-site", dest: "document"));
        run.Cors.Asked.Should().Be(0);

        await run.Middleware().InvokeAsync(Request("POST", "/api/v1/Auth/login", mode: "cors", site: "same-site", dest: "empty", origin: Console));
        run.Cors.Asked.Should().Be(1);
        run.Refused.Should().Be(0);
    }

    [Fact]
    public async Task AnOrigin_IsAllowedExactlyWhenTheHostsCorsPolicyAllowsIt()
    {
        var anyOrigin = new Run(new CorsPolicyBuilder().AllowAnyOrigin().Build());
        await anyOrigin.Middleware().InvokeAsync(Request("POST", "/api/v1/Auth/login", mode: "cors", site: "cross-site", dest: "empty", origin: Elsewhere));
        anyOrigin.Refused.Should().Be(0, "a policy that allows any origin, as Development's does, allows this one");

        var denyAll = new Run(new CorsPolicyBuilder().Build());
        await denyAll.Middleware().InvokeAsync(Request("POST", "/api/v1/Auth/login", mode: "cors", site: "same-site", dest: "empty", origin: Console));
        denyAll.Refused.Should().Be(1, "a policy that allows no origin, as an empty list builds, allows none");
    }

    #endregion

    #region T-D5: the partition apart, in the gateway partitioner's own shape

    [Theory]
    [InlineData("2001:db8:5:1::10")]
    [InlineData("203.0.113.7")]
    public async Task ARequestCountedApart_FillsItsOwnPartition_AtTheSameNumbers_NeverTheNetworks(string address)
    {
        using var wide = new RateLimitWideLayer();
        using var limiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            RateLimitSubject.Address(RateLimitAddress.Parse(address)).FixedWindow(
                BrowserRequestBarrier.PartitionPrefix("v1:", context),
                wide,
                "global",
                () => new FixedWindowRateLimiterOptions { PermitLimit = 2, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

        var images = new List<HttpContext>();
        for (var i = 0; i < 3; i++)
        {
            var image = Request("GET", "/uploads/images/a.png", mode: "no-cors", site: "cross-site", dest: "image");
            await new Run().Middleware(isStatic: true).InvokeAsync(image);
            images.Add(image);
        }

        limiter.AttemptAcquire(images[0]).IsAcquired.Should().BeTrue();
        limiter.AttemptAcquire(images[1]).IsAcquired.Should().BeTrue();
        limiter.AttemptAcquire(images[2]).IsAcquired.Should().BeFalse("the images' partition is full at the bucket's own number");

        var signIn = Request("POST", "/api/v1/Auth/login", mode: "cors", site: "same-site", dest: "empty", origin: Console);
        await new Run().Middleware().InvokeAsync(signIn);
        limiter.AttemptAcquire(signIn).IsAcquired.Should().BeTrue("the network's own partition is whole");
        limiter.AttemptAcquire(signIn).IsAcquired.Should().BeTrue();
        limiter.AttemptAcquire(signIn).IsAcquired.Should().BeFalse("and it is counted at the same number");
    }

    #endregion

    #region T-D6: one code, one status, seven sentences

    [Fact]
    public void TheRefusal_IsAStaticReadonlyField_AsEveryErrorWithoutParameters()
    {
        var field = typeof(BrowserRequestErrors).GetField(nameof(BrowserRequestErrors.ContextNotAllowed), BindingFlags.Public | BindingFlags.Static);

        field.Should().NotBeNull("P7: an error with neither parameters nor metadata is a static readonly field");
        field!.IsInitOnly.Should().BeTrue();
    }

    [Fact]
    public void TheGatewaysRefusal_IsTheApisCatalogCode_AtTheStatusItsTypeMapsTo()
    {
        BrowserRequestBarrier.RefusalCode.Should().Be(BrowserRequestErrors.ContextNotAllowed.Code);

        var gateway = new DefaultHttpContext();
        BrowserRequestBarrier.RecordRefusal(gateway);
        var api = new DefaultHttpContext();
        ProblemMapping.Reject(api, BrowserRequestErrors.ContextNotAllowed);

        gateway.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden).And.Be(api.Response.StatusCode);
        gateway.Items[ProblemItems.Code].Should().Be(api.Items[ProblemItems.Code]);
        api.Items.Should().NotContainKey(ProblemItems.Args);
    }

    [Fact]
    public void TheCode_IsPublishedAsA403CatalogCode_WithItsSentenceInEachOfTheSevenLanguages()
    {
        var code = BrowserRequestErrors.ContextNotAllowed.Code;
        var repository = Path.GetDirectoryName(ApiSourceScan.SolutionDirectory())!;
        using var published = JsonDocument.Parse(File.ReadAllText(Path.Combine(repository, "docs", "api", "error-codes.json")));
        var entry = published.RootElement.GetProperty("codes").EnumerateArray()
            .Should().ContainSingle(item => item.GetProperty("code").GetString() == code).Subject;
        entry.GetProperty("status").GetInt32().Should().Be(403);
        entry.GetProperty("source").GetString().Should().Be("catalog");

        var sentences = new[] { "", ".ar", ".fa", ".fr", ".tr", ".ur", ".zh" }
            .Select(culture => XDocument.Load(Path.Combine(
                    ApiSourceScan.SolutionDirectory(), "Auth_Localization", "Resources", "Errors", $"DomainErrors{culture}.resx"))
                .Root!.Elements("data")
                .Should().ContainSingle(data => (string?)data.Attribute("name") == code).Subject
                .Element("value")!.Value)
            .ToList();

        sentences.Should().OnlyContain(sentence => sentence.Length > 0);
        sentences.Should().OnlyHaveUniqueItems("each language has its own sentence");
        sentences[0].Should().Be(BrowserRequestErrors.ContextNotAllowed.Description);
    }

    #endregion

    #region Helpers

    /// <summary>One run of the barrier, with what it did.</summary>
    private sealed class Run(CorsPolicy? policy = null)
    {
        public bool ReachedNext { get; private set; }

        public int Refused { get; private set; }

        public CapturingLogger<BrowserRequestBarrierMiddleware> Logger { get; } = new();

        public CountingCors Cors { get; } = new(policy ?? new CorsPolicyBuilder().WithOrigins(Console).Build());

        /// <summary>How often the barrier asked whether the endpoint is one people are sent to from other sites.</summary>
        public int NavigableAsked { get; private set; }

        public BrowserRequestBarrierMiddleware Middleware(bool isStatic = false, bool isNavigable = false) => new(
            _ =>
            {
                ReachedNext = true;
                return Task.CompletedTask;
            },
            new BrowserRequestBarrierOptions
            {
                IsStatic = _ => isStatic,
                IsNavigableFromOtherSites = _ =>
                {
                    NavigableAsked++;
                    return isNavigable;
                },
                ClientNetwork = _ => Network,
                Refuse = context =>
                {
                    Refused++;
                    BrowserRequestBarrier.RecordRefusal(context);
                },
            },
            Cors,
            TestRefusalTally.New(),
            Logger);
    }

    /// <summary>A CORS policy provider that answers one policy and counts how often it is asked.</summary>
    private sealed class CountingCors(CorsPolicy policy) : ICorsPolicyProvider
    {
        public int Asked { get; private set; }

        public Task<CorsPolicy?> GetPolicyAsync(HttpContext context, string? policyName)
        {
            Asked++;
            return Task.FromResult<CorsPolicy?>(policy);
        }
    }

    private static HttpContext Request(
        string method, string pathAndQuery, string? mode = null, string? site = null, string? dest = null, string? origin = null)
    {
        var context = new DefaultHttpContext();
        var request = context.Request;
        request.Method = method;
        request.Scheme = "https";
        request.Host = new HostString("auth.example.com");
        var query = pathAndQuery.IndexOf('?', StringComparison.Ordinal);
        request.Path = query < 0 ? pathAndQuery : pathAndQuery[..query];
        request.QueryString = query < 0 ? QueryString.Empty : new QueryString(pathAndQuery[query..]);
        foreach (var (name, value) in new[]
                 {
                     (BrowserRequestRule.ModeHeader, mode), (BrowserRequestRule.SiteHeader, site),
                     (BrowserRequestRule.DestHeader, dest), ("Origin", origin),
                 })
        {
            if (value is not null)
            {
                request.Headers[name] = value;
            }
        }

        return context;
    }

    #endregion
}
