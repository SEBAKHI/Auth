using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Auth.Application.Common.BotDefense;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Authorize;
using Auth.Application.Features.Authentication.ClassifyTokenClient;
using Auth.Application.Features.Authentication.EndSession;
using Auth.Application.Features.Authentication.ExternalLogin;
using Auth.Application.Features.Authentication.Login;
using Auth.Application.Features.Authentication.RefreshToken;
using Auth.Application.Features.Discovery.GetDiscoveryDocument;
using Auth.Application.Features.Organizations.GetInvitationByToken;
using Auth.Application.Features.Passkeys.PasskeyLookup;
using Auth.Application.Features.Users.GetAccountBar;
using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Shared.Http;
using Auth.Shared.RateLimiting;
using Auth_API.Common;
using Auth_API.Common.Errors;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Authentication.FirstParty;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;

namespace Auth_API.Tests.BrowserRequests;

/// <summary>
/// OI-326 B3 on the REAL controllers, with the barrier wired through the API's own wiring where
/// Program.cs puts it: after CORS, before authentication and before the sign-in allowance, the
/// lookup allowance, the token classification and the limiter. A page on another site makes an
/// office's browsers send requests no legitimate use sends, and they spend nothing (T-D2); the
/// legitimate requests of the inventory pass (T-D3); the refusal is the error contract's 403 with
/// CORS's headers (T-D6), and its line names the rule and the network, never the query (T-D7).
/// What a page on another site may still make a browser send (a navigation to an endpoint people are
/// sent to from there, a silent sign-in or a sign-out in a frame) counts apart, never in the network's
/// own partition; a prefetch is refused, and a same-origin request passes (review round 3 of #227).
/// </summary>
public sealed class BrowserRequestBarrierEndpointTests
{
    private const string Login = "/api/v1/Auth/login";
    private const string Lookup = "/api/v1/auth/passkeys/lookup";
    private const string Refresh = "/api/v1/Auth/refresh";
    private const string Token = "/api/v1/Auth/token";
    private const string Authorize = "/api/v1/Auth/authorize";
    private const string EndSession = "/api/v1/Auth/end-session";
    private const string InvitationPreview = "/api/v1/Invitations/preview";

    /// <summary>The office's network: every count here is on it.</summary>
    private const string Office = "203.0.113.7";

    /// <summary>A page on another site, whose origin no list holds.</summary>
    private const string Elsewhere = "https://elsewhere.example.org";

    /// <summary>A linked browser app on another site, whose origin the CORS list holds.</summary>
    private const string LinkedApp = "https://app.example.net";

    /// <summary>What a page on another site makes a browser send with <c>fetch(…, {mode: "no-cors"})</c>.</summary>
    private static readonly Headers NoCorsFromElsewhere = new("no-cors", "cross-site", "empty", Elsewhere);

    private static readonly Headers FromTheConsole = new("cors", "same-site", "empty", FirstPartyHost.ConsoleApp);
    private static readonly Headers FromTheAccountsApp = new("cors", "same-site", "empty", FirstPartyHost.AccountsApp);

    private static readonly HttpStatusCode WrongPassword = (HttpStatusCode)ErrorStatusMap.ToStatusCode(UserErrors.InvalidCredentials);

    private int _verifications;

    #region T-D2: a refused request spends nothing

    [Fact]
    public async Task Login_RefusedRequests_TakeNoPlaceOfTheNetworksSignInAllowance()
    {
        await using var host = await StartAsync();
        for (var i = 0; i < 30; i++)
        {
            await ShouldBeRefusedAsync(await SendAsync(host, HttpMethod.Post, Login, NoCorsFromElsewhere, TextPlain(SignInBody)));
        }

        for (var i = 0; i < 20; i++)
        {
            (await SendAsync(host, HttpMethod.Post, Login, FromTheConsole, Json(SignInBody))).StatusCode
                .Should().Be(WrongPassword, "the network's twenty failures are whole");
        }

        (await SendAsync(host, HttpMethod.Post, Login, FromTheConsole, Json(SignInBody))).StatusCode
            .Should().Be(HttpStatusCode.TooManyRequests, "and the twenty-first is refused at the allowance's own number");
    }

    [Fact]
    public async Task Login_FormsPostedFromAnotherSite_TakeNoPlaceOfTheNetworksSignInAllowance()
    {
        await using var host = await StartAsync();
        var aFormFromElsewhere = new Headers("navigate", "cross-site", "document", Elsewhere);
        for (var i = 0; i < 30; i++)
        {
            await ShouldBeRefusedAsync(await SendAsync(host, HttpMethod.Post, Login, aFormFromElsewhere,
                new FormUrlEncodedContent(new Dictionary<string, string> { ["email"] = "person@example.com", ["password"] = "wrong" })));
        }

        for (var i = 0; i < 20; i++)
        {
            (await SendAsync(host, HttpMethod.Post, Login, FromTheConsole, Json(SignInBody))).StatusCode.Should().Be(WrongPassword);
        }

        (await SendAsync(host, HttpMethod.Post, Login, FromTheConsole, Json(SignInBody))).StatusCode
            .Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task PasskeyLookup_RefusedRequests_TakeNoPlaceOfTheLookupAllowance()
    {
        await using var host = await StartAsync();
        for (var i = 0; i < 30; i++)
        {
            await ShouldBeRefusedAsync(await SendAsync(host, HttpMethod.Post, Lookup, NoCorsFromElsewhere, TextPlain(LookupBody)));
        }

        for (var i = 0; i < 20; i++)
        {
            (await SendAsync(host, HttpMethod.Post, Lookup, FromTheConsole, Json(LookupBody))).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await SendAsync(host, HttpMethod.Post, Lookup, FromTheConsole, Json(LookupBody))).StatusCode
            .Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Refresh_RefusedRequests_AreCountedInNoPartitionOfTheLimiter()
    {
        await using var host = await StartAsync(tokenPermits: 5);
        for (var i = 0; i < 30; i++)
        {
            await ShouldBeRefusedAsync(await SendAsync(host, HttpMethod.Post, Refresh, NoCorsFromElsewhere, TextPlain("{}")));
        }

        for (var i = 0; i < 5; i++)
        {
            (await SendAsync(host, HttpMethod.Post, Refresh, FromTheAccountsApp, Json("{}"))).StatusCode
                .Should().NotBe(HttpStatusCode.TooManyRequests, "the network's token partition is whole");
        }

        (await SendAsync(host, HttpMethod.Post, Refresh, FromTheAccountsApp, Json("{}"))).StatusCode
            .Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task TokenWithAnAssertion_RefusedRequests_ReserveNothingOfTheAssertionFailureAllowance()
    {
        await using var host = await StartAsync(assertionFailures: 3);
        for (var i = 0; i < 30; i++)
        {
            await ShouldBeRefusedAsync(await SendAsync(host, HttpMethod.Post, Token, NoCorsFromElsewhere, AssertionForm()));
        }

        _verifications.Should().Be(0, "no refused request reached the classification");
        var fromTheLinkedApp = new Headers("cors", "cross-site", "empty", LinkedApp);
        for (var i = 0; i < 3; i++)
        {
            (await SendAsync(host, HttpMethod.Post, Token, fromTheLinkedApp, AssertionForm())).StatusCode
                .Should().NotBe(HttpStatusCode.TooManyRequests, "the network's allowance of assertions that do not verify is whole");
        }

        _verifications.Should().Be(3);
        (await SendAsync(host, HttpMethod.Post, Token, fromTheLinkedApp, AssertionForm())).StatusCode
            .Should().Be(HttpStatusCode.TooManyRequests, "the fourth failure is refused before it is verified");
        _verifications.Should().Be(3);
    }

    #endregion

    #region T-D3: the inventory's legitimate requests pass

    public static TheoryData<string, string, Headers?> Legitimate => new()
    {
        { "POST", Login, FromTheConsole },                                                         // TP
        { "GET", "/api/v1/Auth/external-providers", FromTheConsole },                              // TG
        { "GET", "/api/v1/Auth/account-bar", FromTheAccountsApp },                                 // the bar's frame
        { "POST", Refresh, FromTheAccountsApp },                                                   // RP
        { "GET", Authorize + "?client_id=app", new Headers("navigate", "cross-site", "document", null) },   // NV
        { "GET", Authorize + "/resume", new Headers("navigate", "same-site", "document", null) },
        { "GET", EndSession, new Headers("navigate", "cross-site", "document", null) },
        { "GET", Authorize + "?client_id=app&prompt=none", new Headers("navigate", "same-site", "iframe", null) },   // IF
        { "GET", Authorize + "?client_id=app&prompt=none", new Headers("navigate", "cross-site", "iframe", null) },
        { "POST", Token, new Headers("cors", "cross-site", "empty", LinkedApp) },                  // a linked browser app
        { "POST", "/api/v1/Auth/revoke", new Headers("cors", "cross-site", "empty", LinkedApp) },
        { "GET", FirstPartyHost.UploadsPath + "/missing.png", new Headers("no-cors", "cross-site", "image", null) },  // IM
        { "POST", Login, new Headers(null, null, null, FirstPartyHost.ConsoleApp) },               // no Fetch Metadata
        { "GET", EndSession, null },                                                               // a server
        { "GET", FirstPartyHost.UploadsPath + "/fonts/x.woff2", new Headers("cors", "cross-site", "font", "null") },  // the design frame's font
        { "GET", "/.well-known/openid-configuration", new Headers("cors", "cross-site", "empty", LinkedApp) },        // discovery, from a linked app
        { "GET", "/privacy", new Headers("navigate", "cross-site", "document", null) },                              // the public privacy page
    };

    [Theory]
    [MemberData(nameof(Legitimate))]
    public async Task ALegitimateBrowserRequest_PassesTheBarrier_OnItsRealEndpoint(string method, string path, Headers? headers)
    {
        await using var host = await StartAsync();

        var response = await SendAsync(host, new HttpMethod(method), path, headers,
            path is Token or "/api/v1/Auth/revoke" ? AssertionForm() : method == "POST" ? Json("{}") : null);

        (await IsTheBarriersRefusalAsync(response)).Should().BeFalse();
        host.Warnings.Should().NotContain(line => line.StartsWith("Browser request refused", StringComparison.Ordinal));
    }

    #endregion

    #region T-D6, T-D7: the answer and the line

    [Fact]
    public async Task TheRefusal_IsA403ProblemWithTheCode_AndCorsHeadersForAnAllowedOrigin()
    {
        await using var host = await StartAsync();

        var fromTheConsole = await SendAsync(host, HttpMethod.Post, Login, new Headers("no-cors", "same-site", "empty", FirstPartyHost.ConsoleApp), TextPlain(SignInBody));
        await ShouldBeRefusedAsync(fromTheConsole);
        fromTheConsole.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(FirstPartyHost.ConsoleApp);
        using (var problem = JsonDocument.Parse(await fromTheConsole.Content.ReadAsStringAsync()))
        {
            problem.RootElement.GetProperty("status").GetInt32().Should().Be(403);
            problem.RootElement.GetProperty("detail").GetString().Should().Be(BrowserRequestErrors.ContextNotAllowed.Description);
        }

        var fromElsewhere = await SendAsync(host, HttpMethod.Post, Login, NoCorsFromElsewhere, TextPlain(SignInBody));
        await ShouldBeRefusedAsync(fromElsewhere);
        fromElsewhere.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse("CORS answers an origin it does not allow with nothing");
    }

    [Fact]
    public async Task TheRefusalsLine_NamesTheRuleAndTheNetwork_AndNeverTheQuery()
    {
        await using var host = await StartAsync();

        await ShouldBeRefusedAsync(await SendAsync(host, HttpMethod.Get,
            Authorize + "?client_id=app&state=SECRET-STATE&code_challenge=A-CHALLENGE",
            new Headers("navigate", "cross-site", "iframe", null)));

        var line = host.Warnings.Should().ContainSingle(entry => entry.StartsWith("Browser request refused", StringComparison.Ordinal)).Subject;
        line.Should().Be(
            $"Browser request refused GET api/v{{version:apiVersion}}/Auth/authorize: rule 3 (frame-from-another-site), mode navigate, site cross-site, dest iframe, origin none, client {Office}");
        line.Should().NotContain("SECRET-STATE").And.NotContain("A-CHALLENGE").And.NotContain("client_id");
    }

    [Fact]
    public async Task TheRefusalsLine_NamesTheRoutesTemplate_NeverAValueThePathCarries()
    {
        await using var host = await StartAsync();

        await ShouldBeRefusedAsync(await SendAsync(host, HttpMethod.Get, "/privacy/A-VALUE-OF-THE-PATH",
            new Headers("no-cors", "cross-site", "image", null)));

        var line = host.Warnings.Should().ContainSingle(entry => entry.StartsWith("Browser request refused", StringComparison.Ordinal)).Subject;
        line.Should().Contain("GET privacy/{language}: rule 6 (mode-not-allowed)")
            .And.NotContain("A-VALUE-OF-THE-PATH");
    }

    [Fact]
    public async Task TheLimitersLine_NamesTheRoutesTemplate_NeverAValueThePathCarries()
    {
        await using var host = await StartAsync();
        const string passkey = "6f9619ff-8b86-d011-b42d-00c04fc964ff";
        for (var i = 0; i < 20; i++)
        {
            (await SendAsync(host, HttpMethod.Delete, $"/api/v1/auth/passkeys/{passkey}", FromTheAccountsApp)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        (await SendAsync(host, HttpMethod.Delete, $"/api/v1/auth/passkeys/{passkey}", FromTheAccountsApp)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);

        var line = host.Warnings.Should().ContainSingle(entry => entry.StartsWith("Rate limit refused", StringComparison.Ordinal)).Subject;
        line.Should().StartWith("Rate limit refused DELETE api/v{version:apiVersion}/auth/passkeys/{id:guid}: limiter login,")
            .And.NotContain(passkey);
    }

    #endregion

    #region Round 3: what another site may still send counts apart

    /// <summary>
    /// T-E5 (OI-326 PR E): R1, which replaced the authorize policy, counts what another site sends apart as
    /// the policy did: a navigation from another site, and another site's frame asking prompt=none, store
    /// their pending requests in a partition of their own, so the network's own stays whole, and a refusal
    /// there is named so. Deliberate break: key R1 without the barrier's class; red.
    /// </summary>
    [Theory]
    [InlineData("document", "?client_id=app", "cross-site-navigation")]
    [InlineData("iframe", "?client_id=app&prompt=none", "framed-silent-sign-in")]
    public async Task Authorize_WhatAnotherSiteSends_CountsInR1sPartitionApart_LeavingTheNetworksOwnWhole(string dest, string query, string partition)
    {
        await using var host = await StartAsync();
        var keys = new List<string>();
        var now = DateTime.UtcNow;
        host.Sender.Setup(s => s.Send(It.IsAny<AuthorizeCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var limits = Limits(host);
                var ceiling = limits.PendingCeiling(now).Value;
                keys.Add(ceiling.SourceKey);

                // The partition apart is full; the network's own has room.
                return (ErrorOr<AuthorizeResult>)(ceiling.SourceKey.StartsWith(partition + ":", StringComparison.Ordinal)
                    ? limits.RefusePending(ceiling, new PendingRequestRefusal(now.AddSeconds(60), OnWideLayer: false), now)
                    : AuthErrors.InvalidClient);
            });

        var fromAnotherSite = await SendAsync(host, HttpMethod.Get, Authorize + query, new Headers("navigate", "cross-site", dest, null));
        fromAnotherSite.StatusCode.Should().Be(HttpStatusCode.TooManyRequests, "their partition apart is full");
        host.Warnings.Should().ContainSingle(line => line.StartsWith("Rate limit refused", StringComparison.Ordinal))
            .Subject.Should().Contain($"limiter authorize:{partition},", "the line names the partition that ran out");

        var fromTheSameSite = await SendAsync(host, HttpMethod.Get, Authorize + "?client_id=app", new Headers("navigate", "same-site", "document", null));
        fromTheSameSite.StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests, "the network's own partition is whole");
        (await IsTheBarriersRefusalAsync(fromTheSameSite)).Should().BeFalse("a navigation from the same site passes as before");

        keys.Should().Equal([$"{partition}:ip:{Office}", $"ip:{Office}"], "each class is a partition of its own, keyed as the policy was");
    }

    /// <summary>
    /// R2-10 (owner, row 487): a code issued to a navigation from another site counts in that class alone. A
    /// page on another site that keeps sending a person's browser to the authorization endpoint spends the
    /// class's window, at the login numbers, and the refusal is named so; a navigation from the person's own
    /// site still gets its code. Deliberate break: key the code budget without the class; red.
    /// </summary>
    [Fact]
    public async Task Authorize_CodesForNavigationsFromAnotherSite_SpendThatClassAlone_ThePersonsOwnStaysWhole()
    {
        const int loginPermits = 3;
        // The budget's clock stands still, so its window cannot end between the requests.
        var clock = new AdjustableTimeProvider();
        clock.Advance(TimeSpan.Zero);
        await using var host = await StartAsync(loginPermits: loginPermits, codeClock: clock);
        var person = Guid.NewGuid();
        host.Sender.Setup(s => s.Send(It.IsAny<AuthorizeCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var code = Limits(host).TakeCode(person);
                return code.IsError ? code.Errors : new AuthorizeResult { RedirectUrl = "https://app.example.com/callback?code=a-code" };
            });
        var fromAnotherSite = new Headers("navigate", "cross-site", "document", null);

        for (var i = 0; i < loginPermits; i++)
        {
            (await SendAsync(host, HttpMethod.Get, Authorize + "?client_id=app", fromAnotherSite)).StatusCode
                .Should().Be(HttpStatusCode.Redirect, "code {0} of the class's login window", i + 1);
        }

        var refused = await SendAsync(host, HttpMethod.Get, Authorize + "?client_id=app", fromAnotherSite);
        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests, "the class's window is spent");
        host.Warnings.Should().ContainSingle(line => line.StartsWith("Rate limit refused", StringComparison.Ordinal))
            .Subject.Should().Contain("limiter authorize-code:cross-site-navigation,", "the line names the class that ran out");

        (await SendAsync(host, HttpMethod.Get, Authorize + "?client_id=app", new Headers("navigate", "same-site", "document", null))).StatusCode
            .Should().Be(HttpStatusCode.Redirect, "the person's own class is whole");
    }

    [Fact]
    public async Task EndSession_NavigationsFromAnotherSite_LeaveTheNetworksRefreshPartitionWhole()
    {
        await using var host = await StartAsync(tokenPermits: 3);
        var fromAnotherSite = new Headers("navigate", "cross-site", "document", null);
        for (var i = 0; i < 3; i++)
        {
            (await SendAsync(host, HttpMethod.Get, EndSession + "?client_id=app", fromAnotherSite)).StatusCode
                .Should().NotBe(HttpStatusCode.TooManyRequests);
        }

        (await SendAsync(host, HttpMethod.Get, EndSession + "?client_id=app", fromAnotherSite)).StatusCode
            .Should().Be(HttpStatusCode.TooManyRequests, "the token policy counts them apart, at its own number");

        for (var i = 0; i < 3; i++)
        {
            (await SendAsync(host, HttpMethod.Post, Refresh, FromTheAccountsApp, Json("{}"))).StatusCode
                .Should().NotBe(HttpStatusCode.TooManyRequests, "the network's refreshes are whole");
        }

        (await SendAsync(host, HttpMethod.Post, Refresh, FromTheAccountsApp, Json("{}"))).StatusCode
            .Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task InvitationPreview_AFormPostedFromAnotherSite_IsRefused_AndTheSignInAllowanceStaysWhole()
    {
        await using var host = await StartAsync();
        for (var i = 0; i < 30; i++)
        {
            await ShouldBeRefusedAsync(await SendAsync(host, HttpMethod.Post, InvitationPreview,
                new Headers("navigate", "cross-site", "document", Elsewhere), new FormUrlEncodedContent([new("token", "a-token")])));
        }

        host.Warnings.Should().ContainSingle(line => line.Contains("rule 2 (form-from-an-origin-not-allowed)", StringComparison.Ordinal),
            "the first refusal of a minute is written, and the rest are counted");
        host.EndTheRefusalMinute();
        host.Warnings.Should().Contain(
            $"Browser request refused by rule 2 (form-from-an-origin-not-allowed): 29 more within a minute, client {Office}");
        for (var i = 0; i < 20; i++)
        {
            (await SendAsync(host, HttpMethod.Post, Login, FromTheConsole, Json(SignInBody))).StatusCode
                .Should().Be(WrongPassword, "the network's twenty failures are whole");
        }

        (await SendAsync(host, HttpMethod.Post, Login, FromTheConsole, Json(SignInBody))).StatusCode
            .Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task EndSession_ASignOutAnotherSiteFrames_GetsItsRedirectToTheRegisteredReturnAddress()
    {
        await using var host = await StartAsync();
        const string returnAddress = LinkedApp + "/signed-out?state=s";
        host.Sender.Setup(s => s.Send(It.IsAny<EndSessionCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<EndSessionResult>)new EndSessionResult { RedirectUrl = returnAddress });

        var response = await SendAsync(host, HttpMethod.Get,
            EndSession + "?client_id=app&state=s&post_logout_redirect_uri=" + Uri.EscapeDataString(LinkedApp + "/signed-out"),
            new Headers("navigate", "cross-site", "iframe", null));

        response.StatusCode.Should().Be(HttpStatusCode.Found, "a linked page another site frames signs out (row 478)");
        response.Headers.Location.Should().Be(new Uri(returnAddress));
        host.Warnings.Should().NotContain(line => line.StartsWith("Browser request refused", StringComparison.Ordinal));
    }

    [Fact]
    public async Task APrefetch_IsRefused_EvenToAnEndpointPeopleAreSentTo()
    {
        await using var host = await StartAsync();
        foreach (var purpose in new[] { "prefetch", "prefetch;prerender", "prefetch;anonymous-client-ip" })
        {
            await ShouldBeRefusedAsync(await SendAsync(host, HttpMethod.Get, Authorize + "?client_id=app",
                new Headers("navigate", "cross-site", "document", null, purpose)));
        }

        host.EndTheRefusalMinute();
        host.Warnings.Where(line => line.Contains("rule 2 (prefetch)", StringComparison.Ordinal)).Should().HaveCount(2)
            .And.Contain($"Browser request refused by rule 2 (prefetch): 2 more within a minute, client {Office}", "each of the three was refused by that rule");
    }

    [Fact]
    public async Task Favicon_ASameOriginNoCorsRead_Passes()
    {
        await using var host = await StartAsync();

        var response = await SendAsync(host, HttpMethod.Get, "/favicon.ico", new Headers("no-cors", "same-origin", "image", null));

        (await IsTheBarriersRefusalAsync(response)).Should().BeFalse("only a page on this origin makes the browser say same-origin (row 479)");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound, "it went on to routing, which has no such file");
        host.Warnings.Should().NotContain(line => line.StartsWith("Browser request refused", StringComparison.Ordinal));
    }

    #endregion

    #region Host and requests

    /// <summary>
    /// The three Fetch Metadata values, the origin and the <c>Sec-Purpose</c> a browser sends; null
    /// for one it leaves out.
    /// </summary>
    public sealed record Headers(string? Mode, string? Site, string? Dest, string? Origin, string? Purpose = null);

    private const string SignInBody = """{"email":"person@example.com","password":"wrong"}""";
    private const string LookupBody = """{"email":"person@example.com"}""";

    private async Task<FirstPartyHost> StartAsync(int tokenPermits = 100, int assertionFailures = 100, int loginPermits = 20, TimeProvider? codeClock = null)
    {
        var host = await FirstPartyHost.StartAsync(
            [FirstPartyHost.ConsoleApp, FirstPartyHost.AccountsApp],
            cookieEnabled: false,
            corsOrigins: [FirstPartyHost.ConsoleApp, FirstPartyHost.AccountsApp, FirstPartyHost.Apex, LinkedApp],
            // The account bar answers the accounts app only.
            configureIdp: settings => settings.AccountsBaseUrl = FirstPartyHost.AccountsApp,
            configureRateLimiter: options => Policies(options, tokenPermits),
            signInAllowance: new BotDefenseSettings(),
            browserRequestBarrier: true,
            tokenAssertionFailures: new TokenAssertionFailureBudget(() => 0, () => new FixedWindowBudget(assertionFailures, 3600)),
            authorizationNumbers: () => new FixedWindowBudget(1000, 3600),
            loginNumbers: () => new FixedWindowBudget(loginPermits, 60),
            codeClock: codeClock);

        // What each handler answers when the request reaches it: these tests are about what runs before.
        host.Sender.Setup(s => s.Send(It.IsAny<LoginCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<LoginResponse>)UserErrors.InvalidCredentials);
        host.Sender.Setup(s => s.Send(It.IsAny<PasskeyLookupQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<bool>)false);
        host.Sender.Setup(s => s.Send(It.IsAny<ClassifyTokenClientQuery>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<VerifiedTokenClient>> _, CancellationToken _) =>
            {
                Interlocked.Increment(ref _verifications);
                return Task.FromResult((ErrorOr<VerifiedTokenClient>)AuthErrors.InvalidClient);
            });
        host.Sender.Setup(s => s.Send(It.IsAny<RefreshTokenCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<TokenResponse>)AuthErrors.InvalidClient);
        host.Sender.Setup(s => s.Send(It.IsAny<AuthorizeCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<AuthorizeResult>)AuthErrors.InvalidClient);
        host.Sender.Setup(s => s.Send(It.IsAny<ResumeAuthorizationCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<AuthorizeResult>)AuthErrors.InvalidClient);
        host.Sender.Setup(s => s.Send(It.IsAny<EndSessionCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<EndSessionResult>)AuthErrors.InvalidClient);
        host.Sender.Setup(s => s.Send(It.IsAny<GetExternalProvidersQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<IReadOnlyList<ExternalAuthProviderResponse>>)new List<ExternalAuthProviderResponse>());
        host.Sender.Setup(s => s.Send(It.IsAny<GetAccountBarQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<AccountBarResult>)AccountBarResult.SignIn);
        host.Sender.Setup(s => s.Send(It.IsAny<GetDiscoveryDocumentQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<DiscoveryDocumentDto>)AuthErrors.InvalidClient);
        host.Sender.Setup(s => s.Send(It.IsAny<GetInvitationByTokenQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<InvitationPreviewDto>)OrganizationErrors.InvitationNotFoundByToken);
        return host;
    }

    /// <summary>The policies of the endpoints these tests call, as Program.cs registers them, at small numbers.</summary>
    private static void Policies(RateLimiterOptions options, int tokenPermits)
    {
        var wide = new RateLimitWideLayer();
        RateLimitSubject Caller(HttpContext httpContext) =>
            RateLimitSubject.Caller(httpContext, RateLimitAddress.Parse(httpContext.ResolveClientAddress().Address));

        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddPolicy("login", httpContext =>
            SignInAdmission.Of(httpContext) is { } signIn
                ? signIn.Partition(0)
                : Caller(httpContext).FixedWindow("v0:", wide, "login", () => new FixedWindowBudget(20, 60).Options()));
        options.AddPolicy("passkey-lookup", httpContext =>
            PasskeyLookupAdmission.Of(httpContext) is { } lookup
                ? lookup.Partition(0)
                : Caller(httpContext).FixedWindow("v0:", wide, "passkey-lookup", () => new FixedWindowBudget(20, 60).Options()));
        options.AddPolicy("token", httpContext =>
            TokenRequestClass.Of(httpContext).Partition(
                0,
                RateLimitAddress.Parse(httpContext.ResolveClientAddress().Address),
                wide,
                "token",
                perAddress: () => new FixedWindowBudget(tokenPermits, 60),
                perApplication: () => new FixedWindowBudget(1000, 60)));
        options.AddPolicy("sign-in-page", httpContext =>
            Caller(httpContext).FixedWindow("v0:", wide, "sign-in-page", () => new FixedWindowBudget(1000, 60).Options()));
        options.AddPolicy("public-surface", _ => RateLimitPartition.GetNoLimiter("public-surface"));
        options.OnRejected = RateLimitRefusal.OnRejected;
    }

    /// <summary>The limits of the request the host is serving: what the handler would ask (OI-326 PR E).</summary>
    private static IAuthorizationRequestLimits Limits(FirstPartyHost host) =>
        host.Services.GetRequiredService<IHttpContextAccessor>().HttpContext!.RequestServices.GetRequiredService<IAuthorizationRequestLimits>();

    private static Task<HttpResponseMessage> SendAsync(
        FirstPartyHost host, HttpMethod method, string pathAndQuery, Headers? headers, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, pathAndQuery) { Content = content };
        request.ForwardedFor(Office);
        if (headers is not null)
        {
            Add(BrowserRequestRule.ModeHeader, headers.Mode);
            Add(BrowserRequestRule.SiteHeader, headers.Site);
            Add(BrowserRequestRule.DestHeader, headers.Dest);
            Add("Origin", headers.Origin);
            Add(BrowserRequestRule.PurposeHeader, headers.Purpose);
        }

        return host.Client.SendAsync(request);

        void Add(string name, string? value)
        {
            if (value is not null)
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }
    }

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    /// <summary>What a no-cors request may carry: a body a page cannot label JSON.</summary>
    private static StringContent TextPlain(string body) => new(body, Encoding.UTF8, "text/plain");

    private static FormUrlEncodedContent AssertionForm() => new(new Dictionary<string, string>
    {
        ["grant_type"] = "refresh_token",
        ["refresh_token"] = "r",
        ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer",
        ["client_assertion"] = "not.a.verified.assertion",
    });

    private static async Task<bool> IsTheBarriersRefusalAsync(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.Forbidden
        && response.Content.Headers.ContentType?.MediaType == "application/problem+json"
        && await FirstPartyHost.ProblemCodeAsync(response) == BrowserRequestErrors.ContextNotAllowed.Code;

    /// <summary>T-D6: the barrier's refusal, as the error contract writes it.</summary>
    private static async Task ShouldBeRefusedAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        (await FirstPartyHost.ProblemCodeAsync(response)).Should().Be(BrowserRequestErrors.ContextNotAllowed.Code);
    }

    #endregion
}
