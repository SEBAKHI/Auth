using System.Net;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.EndSession;
using Auth.Application.Features.Authentication.Logout;
using Auth.Application.Features.Authentication.LogoutWithIdpSessionCookie;
using Auth.Application.Features.Authentication.LogoutWithRefreshCookie;
using Auth.Application.Features.Authentication.RefreshToken;
using Auth.Application.Features.Users.GetAccountBar;
using Auth.Infrastructure.Authentication;
using Auth.Shared.RateLimiting;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Authentication.FirstParty;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using static Auth_API.Tests.Authentication.FirstParty.FirstPartyHost;

namespace Auth_API.Tests.RateLimiting.Identity;

/// <summary>
/// OI-326 PR D on the REAL controllers and their session filter, with the identity the handlers mint
/// (their own tests: <c>LoginResponseBuilderStaySignedInTests</c>, <c>RefreshTokenCommandHandlerTests</c>,
/// <c>GetAccountBarQueryHandlerTests</c>). T-D1: the identity is written beside the sign-on cookie on the
/// eleven sign-in exits, with its attributes and lifetime; by a refresh that confirmed its session; by the
/// account bar, whose answer stays no-store; nowhere the sign-on cookie and no confirmed session are; and
/// cleared in the five places that clear the sign-on cookie. T-D2: its shape, on the real signer.
/// </summary>
public sealed class RateLimitIdentityCookieTests
{
    private const string LoginBody = """{"email":"a@b.c","password":"x"}""";

    #region T-D1: written beside the sign-on cookie

    /// <summary>The eleven sign-in exits (FirstPartySignInExitCoverageTests), each with a body its action binds.</summary>
    public static TheoryData<string, string, bool> SignInExits()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var persistent in new[] { false, true })
        {
            data.Add("/api/v1/auth/login", LoginBody, persistent);
            data.Add("/api/v1/auth/registration/complete", """{"pendingId":"p","otp":"123456","password":"x","firstName":"a","lastName":"b"}""", persistent);
            data.Add("/api/v1/auth/email-code/sign-in", """{"pendingId":"p","otp":"123456"}""", persistent);
            data.Add("/api/v1/auth/email-code/recover", """{"pendingId":"p","otp":"123456"}""", persistent);
            data.Add("/api/v1/auth/external-login", """{"provider":"google","idToken":"x"}""", persistent);
            data.Add("/api/v1/auth/verify-email", """{"email":"a@b.c","otp":"123456"}""", persistent);
            data.Add("/api/v1/auth/deletion/recover", """{"email":"a@b.c","password":"x"}""", persistent);
            data.Add("/api/v1/auth/deletion/recover-external", """{"provider":"google","idToken":"x"}""", persistent);
            data.Add("/api/v1/auth/2fa/verify", """{"challengeToken":"c","code":"123456"}""", persistent);
            data.Add("/api/v1/auth/passkeys/assertion/verify", """{"credential":{"id":"x"}}""", persistent);
            data.Add("/api/v1/auth/passkeys/assertion/recover", """{"credential":{"id":"x"}}""", persistent);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(SignInExits))]
    public async Task EachSignInExit_WritesTheIdentity_BesideTheSignOnCookie_WithItsAttributesAndLifetime(string path, string body, bool persistent)
    {
        await using var host = await StartAsync([ConsoleApp, AccountsApp], cookieEnabled: true);
        var signIn = SignIn(persistent: persistent);
        SignsIn(host, signIn);

        var before = DateTime.UtcNow;
        var response = await host.PostAsync(path, body, origin: AccountsApp);
        var after = DateTime.UtcNow;

        response.StatusCode.Should().Be(HttpStatusCode.OK, path);
        var signOn = Header(response, "auth_idp");
        var identity = Header(response, RateLimitIdentity.CookieName);
        signOn.Should().NotBeNull(path);
        identity.Should().NotBeNull("{0} writes the identity beside the sign-on cookie", path);
        // Its Max-Age counts down to the session's end from when it is written, so it may be a second short of
        // the sign-on cookie's; every other attribute is the same.
        Attributes(identity!).Where(NotMaxAge).Should().Equal(Attributes(signOn!).Where(NotMaxAge), "the identity has the sign-on cookie's attributes");
        Attributes(identity!).Should().Contain(["httponly", "secure", "samesite=lax", "path=/"])
            .And.NotContain(attribute => attribute.StartsWith("domain=", StringComparison.Ordinal), "host-only, never a parent-domain cookie");
        if (persistent)
        {
            MaxAge(signOn!).Should().Be(604800, "the sign-on cookie of a session that outlives the browser: its seven days");
            MaxAgeShouldBeUntil(identity!, signIn.RateLimitIdentity!.CookieExpiresAt, before, after, "and the identity's: until the same session's end");
        }
        else
        {
            Attributes(identity!).Should().NotContain(attribute => attribute.StartsWith("max-age=", StringComparison.Ordinal) || attribute.StartsWith("expires=", StringComparison.Ordinal),
                "a browser session: it ends with the browser, as the sign-on cookie does");
            MaxAge(signOn!).Should().BeNull();
        }

        (await PersonOf(host, Value(identity!))).Should().Be(SignedInUser.ToString(), "it names the person signed in");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefreshThatConfirmedItsSession_WritesTheIdentityItCarries(bool persistent)
    {
        await using var host = await StartAsync([ConsoleApp], cookieEnabled: true);
        var person = Guid.NewGuid();
        var ends = DateTime.UtcNow.AddHours(5);
        host.Sender.Setup(s => s.Send(It.IsAny<RefreshTokenCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<TokenResponse>)(Tokens(userId: person) with
            {
                RateLimitIdentity = new RateLimitIdentityGrant(Signer.GenerateRateLimitIdentity(person, ends), persistent ? ends : null)
            }));

        var before = DateTime.UtcNow;
        var response = await host.PostAsync("/api/v1/auth/refresh", """{"refreshToken":"a-refresh-token"}""", origin: ConsoleApp);
        var after = DateTime.UtcNow;

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var identity = Header(response, RateLimitIdentity.CookieName);
        identity.Should().NotBeNull("a refresh that confirmed its session gives the identity back");
        Header(response, "auth_idp").Should().BeNull("a refresh writes no sign-on cookie");
        (await PersonOf(host, Value(identity!))).Should().Be(person.ToString());
        Attributes(identity!).Should().Contain(["httponly", "secure", "samesite=lax", "path=/"]);
        MaxAgeShouldBeUntil(identity!, persistent ? ends : null, before, after, "the cookie lasts until the session's end, as the session's cookie does");
        (await response.Content.ReadAsStringAsync()).Should().NotContain(Value(identity!), "never in the body");
    }

    public static TheoryData<string> NoIdentity => new()
    {
        "a refresh that confirmed no session",
        "a sign-in waiting on its second factor",
        "a sign-in whose session was not minted",
    };

    [Theory]
    [MemberData(nameof(NoIdentity))]
    public async Task NoIdentityIsWritten_WhereNoSessionWasMintedOrConfirmed(string what)
    {
        await using var host = await StartAsync([ConsoleApp], cookieEnabled: true);
        HttpResponseMessage response;
        if (what == "a refresh that confirmed no session")
        {
            host.Sender.Setup(s => s.Send(It.IsAny<RefreshTokenCommand>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((ErrorOr<TokenResponse>)Tokens(userId: SignedInUser));
            response = await host.PostAsync("/api/v1/auth/refresh", """{"refreshToken":"a-refresh-token"}""", origin: ConsoleApp);
        }
        else
        {
            SignsIn(host, what == "a sign-in whose session was not minted"
                ? SignIn() with { IdpSessionToken = null, IdpSessionId = null, RateLimitIdentity = null }
                : new LoginResponse { RequiresTwoFactor = true, TwoFactorChallengeToken = "challenge" });
            response = await host.PostAsync("/api/v1/auth/login", LoginBody, origin: ConsoleApp);
        }

        response.StatusCode.Should().Be(HttpStatusCode.OK, what);
        Header(response, "auth_idp").Should().BeNull(what);
        Header(response, RateLimitIdentity.CookieName).Should().BeNull("{0} writes no identity", what);
    }

    #endregion

    #region T-D1: cleared where the sign-on cookie is

    public static TheoryData<string> Clears => new()
    {
        "a sign-in that minted no session, over another",
        "POST end-session",
        "POST logout",
        "POST logout/cookie without the refresh cookie",
        "POST logout/cookie with the refresh cookie",
    };

    [Theory]
    [MemberData(nameof(Clears))]
    public async Task TheIdentity_IsCleared_WhereverTheSignOnCookieIs(string where)
    {
        await using var host = await StartAsync([ConsoleApp, AccountsApp], cookieEnabled: true);
        var session = Guid.NewGuid();
        var presented = new[] { "auth_idp=previous-token", $"{RateLimitIdentity.CookieName}=previous-identity" };
        var response = where switch
        {
            "a sign-in that minted no session, over another" => await Arranged(
                () => SignsIn(host, SignIn() with { IdpSessionToken = null, IdpSessionId = null, RateLimitIdentity = null }),
                () => host.PostAsync("/api/v1/auth/login", LoginBody, origin: ConsoleApp, cookies: presented)),
            "POST end-session" => await Arranged(
                () => host.Sender.Setup(s => s.Send(It.IsAny<ConfirmEndSessionCommand>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((ErrorOr<Success>)Result.Success),
                () => host.PostAsync("/api/v1/auth/end-session", "{}", origin: AccountsApp, cookies: presented)),
            "POST logout" => await Arranged(
                () => host.Sender.Setup(s => s.Send(It.IsAny<LogoutCommand>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((ErrorOr<Success>)Result.Success),
                () => host.PostAsync("/api/v1/auth/logout", """{"logoutAllDevices":false}""", origin: ConsoleApp, cookies: presented, signedIn: true)),
            "POST logout/cookie without the refresh cookie" => await Arranged(
                () => host.Sender.Setup(s => s.Send(It.IsAny<LogoutWithIdpSessionCookieCommand>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((ErrorOr<LogoutWithIdpSessionCookieResult>)new LogoutWithIdpSessionCookieResult(true)),
                () => host.PostAsync("/api/v1/auth/logout/cookie", $$"""{"sessionId":"{{session}}"}""", origin: ConsoleApp, cookies: presented)),
            _ => await Arranged(
                () => host.Sender.Setup(s => s.Send(It.IsAny<LogoutWithRefreshCookieCommand>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((ErrorOr<LogoutWithRefreshCookieResult>)new LogoutWithRefreshCookieResult(true)),
                () => host.PostAsync("/api/v1/auth/logout/cookie", $$"""{"sessionId":"{{session}}"}""", origin: ConsoleApp,
                    cookies: [.. presented, $"{RefreshCookieOf(ConsoleApp)}=live-token"])),
        };

        response.IsSuccessStatusCode.Should().BeTrue(where);
        Header(response, "auth_idp")!.ToLowerInvariant().Should().StartWith("auth_idp=;", where);
        var identity = Header(response, RateLimitIdentity.CookieName);
        identity.Should().NotBeNull("{0} clears the identity with the sign-on cookie", where);
        identity!.ToLowerInvariant().Should().StartWith($"{RateLimitIdentity.CookieName}=;").And.Contain("expires=thu, 01 jan 1970");
        Attributes(identity).Where(attribute => !attribute.StartsWith("expires=", StringComparison.Ordinal))
            .Should().Equal(Attributes(Header(response, "auth_idp")!).Where(attribute => !attribute.StartsWith("expires=", StringComparison.Ordinal)),
                "cleared with the attributes it was written with, as the sign-on cookie is");
    }

    #endregion

    #region T-D1: given back by the account bar

    public static TheoryData<string, string?> PresentedIdentities => new()
    {
        { "none", null },
        { "one that does not verify", null },
        { "a valid one", "the person it names" },
    };

    /// <summary>
    /// The bar asks its query with the person the request's verified identity names, and no one else, and with
    /// when that identity ends, which the record renews it ahead by (row 484 (a)).
    /// </summary>
    [Theory]
    [MemberData(nameof(PresentedIdentities))]
    public async Task TheAccountBar_AsksWithThePersonItsVerifiedIdentityNames(string presented, string? expected)
    {
        await using var host = await StartBarAsync();
        var person = Guid.NewGuid();
        GetAccountBarQuery? asked = null;
        host.Sender.Setup(s => s.Send(It.IsAny<GetAccountBarQuery>(), It.IsAny<CancellationToken>()))
            .Callback((IRequest<ErrorOr<AccountBarResult>> query, CancellationToken _) => asked = (GetAccountBarQuery)query)
            .ReturnsAsync((ErrorOr<AccountBarResult>)AccountBarResult.SignIn);

        var valid = Signer.GenerateRateLimitIdentity(person, MintedIdpSessionEnds);
        await BarAsync(host, presented switch
        {
            "none" => null,
            "one that does not verify" => "not-an-identity",
            _ => valid,
        });

        asked.Should().NotBeNull();
        asked!.IdpSessionToken.Should().Be("a-session");
        asked.RateLimitIdentityPerson.Should().Be(expected is null ? null : person.ToString(), "{0} presented", presented);
        asked.RateLimitIdentityEndsAt.Should().Be(expected is null ? null : new JsonWebToken(valid).ValidTo, "and when it ends");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheAccountBar_WritesTheIdentityItsQueryGivesBack_AndItsAnswerStaysNoStore(bool persistent)
    {
        await using var host = await StartBarAsync();
        var person = Guid.NewGuid();
        var ends = DateTime.UtcNow.AddHours(3);
        Bar(host, new RateLimitIdentityGrant(Signer.GenerateRateLimitIdentity(person, ends), persistent ? ends : null));

        var before = DateTime.UtcNow;
        var response = await BarAsync(host, identity: null);
        var after = DateTime.UtcNow;

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue("the answer that carries the cookie is never stored");
        var identity = Header(response, RateLimitIdentity.CookieName);
        identity.Should().NotBeNull();
        Attributes(identity!).Should().Contain(["httponly", "secure", "samesite=lax", "path=/"])
            .And.NotContain(attribute => attribute.StartsWith("domain=", StringComparison.Ordinal));
        MaxAgeShouldBeUntil(identity!, persistent ? ends : null, before, after, "until the session's end, as the session's cookie");
        (await PersonOf(host, Value(identity!))).Should().Be(person.ToString());
        (await response.Content.ReadAsStringAsync()).Should().NotContain(Value(identity!), "never in the body");
    }

    [Fact]
    public async Task TheAccountBar_WritesNoIdentity_WhenItsQueryGivesNone()
    {
        await using var host = await StartBarAsync();
        Bar(host, identity: null);

        var response = await BarAsync(host, Signer.GenerateRateLimitIdentity(Guid.NewGuid(), MintedIdpSessionEnds));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        SetCookies(response).Should().BeEmpty("the browser's identity already names the session's person");
    }

    /// <summary>
    /// Review of #231 (R2-3): when the query says the presented identity names someone else, the bar expires it, with
    /// the attributes it was written with, writes no identity in its place, and leaves the sign-on cookie alone.
    /// </summary>
    [Fact]
    public async Task TheAccountBar_ExpiresTheIdentity_WhenItsQuerySaysItNamesSomeoneElse()
    {
        await using var host = await StartBarAsync();
        host.Sender.Setup(s => s.Send(It.IsAny<GetAccountBarQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<AccountBarResult>)new AccountBarResult(
                false, new AccountBarDto { Name = "A", Email = "a@example.com" }, ExpiresRateLimitIdentity: true));

        var response = await BarAsync(host, Signer.GenerateRateLimitIdentity(Guid.NewGuid(), MintedIdpSessionEnds));

        response.StatusCode.Should().Be(HttpStatusCode.OK, "the bar is drawn for the session's person");
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        var expired = Header(response, RateLimitIdentity.CookieName);
        expired.Should().NotBeNull("the bar expires the identity");
        expired!.ToLowerInvariant().Should().StartWith($"{RateLimitIdentity.CookieName}=;").And.Contain("expires=thu, 01 jan 1970");
        Attributes(expired).Should().Contain(["httponly", "secure", "samesite=lax", "path=/"])
            .And.NotContain(attribute => attribute.StartsWith("domain=", StringComparison.Ordinal));
        Header(response, "auth_idp").Should().BeNull("the session's own cookie stays");
    }

    [Fact]
    public async Task TheAccountBar_WritesNoIdentity_WithoutALiveSession()
    {
        await using var host = await StartBarAsync();
        host.Sender.Setup(s => s.Send(It.IsAny<GetAccountBarQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<AccountBarResult>)AccountBarResult.SignIn);

        var response = await BarAsync(host, identity: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        SetCookies(response).Should().BeEmpty("no session, no identity");
    }

    #endregion

    #region T-D1: who asks for one

    /// <summary>
    /// Review of #231 (R2-1): only the first-party refresh, whose answer writes the browser's cookies, asks for the
    /// identity; the token endpoint's refresh grant never does, so none is signed there to be dropped.
    /// </summary>
    [Fact]
    public async Task OnlyTheFirstPartyRefresh_AsksForTheIdentity_NeverTheTokenEndpointsRefreshGrant()
    {
        await using var host = await StartAsync([ConsoleApp], cookieEnabled: true);
        var asked = new List<RefreshTokenCommand>();
        host.Sender.Setup(s => s.Send(It.IsAny<RefreshTokenCommand>(), It.IsAny<CancellationToken>()))
            .Callback((IRequest<ErrorOr<TokenResponse>> command, CancellationToken _) => asked.Add((RefreshTokenCommand)command))
            .ReturnsAsync((ErrorOr<TokenResponse>)Tokens());

        await host.PostAsync("/api/v1/auth/refresh", """{"refreshToken":"a-refresh-token"}""", origin: ConsoleApp);
        await host.Client.PostAsync("/api/v1/auth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = "a-refresh-token",
        }));

        asked.Select(command => command.IssuesRateLimitIdentity).Should().Equal([true, false],
            "the refresh endpoint asks; the token endpoint's refresh grant never does");
    }

    #endregion

    #region T-D2: its shape

    [Fact]
    public async Task TheIdentity_IsAnRs256JwsUnderTheCurrentKey_WithItsOwnTypeAudienceAndIssuer()
    {
        await using var host = await StartAsync([ConsoleApp], cookieEnabled: true);
        SignsIn(host, SignIn(persistent: true));

        var token = new JsonWebToken(Value(Header(await host.PostAsync("/api/v1/auth/login", LoginBody, origin: ConsoleApp), RateLimitIdentity.CookieName)!));

        token.Alg.Should().Be("RS256");
        token.Kid.Should().Be(Signer.SigningKeys.Current.Key.KeyId).And.NotBeNullOrEmpty("the current key's id");
        token.Typ.Should().Be("rl+jwt");
        token.Claims.Select(claim => claim.Type).Should().BeEquivalentTo(["iss", "aud", "sub", "exp"], "exactly these four claims");
        token.Issuer.Should().Be(SignerSettings.Issuer, "the issuer the schemes were built with");
        token.Audiences.Should().Equal("urn:authsystem:rate-limit-identity");
        token.Subject.Should().Be(SignedInUser.ToString());
    }

    /// <summary>
    /// Its end is the earlier of the session's end and the end of an access token minted now, read live as
    /// the access token reads its lifetime: it stops counting a person whose session ended on the server, or
    /// whose account was locked, when that person's access tokens stop.
    /// </summary>
    [Theory]
    [InlineData(15, 7 * 24 * 60)]
    [InlineData(15, 5)]
    [InlineData(60, 30)]
    [InlineData(5, 7 * 24 * 60)]
    public void TheIdentitysEnd_IsTheEarlierOfTheSessionsEnd_AndAnAccessTokensLifetime(int accessTokenMinutes, int sessionMinutes)
    {
        var signer = SignerWithAccessTokensOf(accessTokenMinutes);
        var before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var sessionEnds = DateTime.UtcNow.AddMinutes(sessionMinutes);

        var exp = new DateTimeOffset(new JsonWebToken(signer.GenerateRateLimitIdentity(Guid.NewGuid(), sessionEnds)).ValidTo).ToUnixTimeSeconds();
        var after = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        if (sessionMinutes < accessTokenMinutes)
        {
            exp.Should().Be(new DateTimeOffset(sessionEnds).ToUnixTimeSeconds(), "the session ends first");
        }
        else
        {
            exp.Should().BeInRange(before + accessTokenMinutes * 60, after + accessTokenMinutes * 60, "an access token minted now ends first");
        }
    }

    /// <summary>
    /// A session's end read from the database has no kind: it is the same instant as UTC, and a local time is
    /// converted. On a machine in UTC the unspecified row cannot tell the two readings apart; on any other it can.
    /// </summary>
    [Theory]
    [InlineData(DateTimeKind.Utc)]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public void TheIdentitysEnd_IsTheSessionsInstant_WhateverTheKindOfItsTime(DateTimeKind kind)
    {
        var sessionEnds = DateTime.UnixEpoch.AddSeconds(DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds());
        var given = kind == DateTimeKind.Local ? sessionEnds.ToLocalTime() : DateTime.SpecifyKind(sessionEnds, kind);

        new JsonWebToken(Signer.GenerateRateLimitIdentity(Guid.NewGuid(), given)).ValidTo.Should().Be(sessionEnds);
    }

    #endregion

    private static void SignsIn(FirstPartyHost host, LoginResponse response)
    {
        host.Sender.Setup(s => s.Send(It.IsAny<IRequest<ErrorOr<LoginResponse>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<LoginResponse>)response);
        host.Sender.Setup(s => s.Send(It.IsAny<IRequest<ErrorOr<VerifyEmailResult>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<VerifyEmailResult>)new VerifyEmailResult(response));
    }

    private static async Task<HttpResponseMessage> Arranged(Action arrange, Func<Task<HttpResponseMessage>> send)
    {
        arrange();
        return await send();
    }

    /// <summary>The hosts' own signer, with access tokens of <paramref name="minutes"/> minutes, read live.</summary>
    private static JwtTokenService SignerWithAccessTokensOf(int minutes)
    {
        var live = new JwtSettings
        {
            Issuer = SignerSettings.Issuer,
            Audience = SignerSettings.Audience,
            KeyId = SignerSettings.KeyId,
            PrivateKeyPem = SignerSettings.PrivateKeyPem,
            AccessTokenLifetimeMinutes = minutes,
        };
        return new JwtTokenService(SignerSettings, Signer.SigningKeys, Mock.Of<IOptionsMonitor<JwtSettings>>(monitor => monitor.CurrentValue == live));
    }

    private static Task<FirstPartyHost> StartBarAsync() =>
        StartAsync([ConsoleApp, AccountsApp], cookieEnabled: false, configureIdp: settings => settings.AccountsBaseUrl = AccountsApp);

    private static void Bar(FirstPartyHost host, RateLimitIdentityGrant? identity) =>
        host.Sender.Setup(s => s.Send(It.IsAny<GetAccountBarQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<AccountBarResult>)new AccountBarResult(false, new AccountBarDto { Name = "A", Email = "a@example.com" }, identity));

    /// <summary>The bar's read, as the accounts app's frame sends it: its Origin, the sign-on cookie and the identity if any.</summary>
    private static Task<HttpResponseMessage> BarAsync(FirstPartyHost host, string? identity)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/account-bar");
        request.Headers.TryAddWithoutValidation("Origin", AccountsApp);
        request.Headers.TryAddWithoutValidation("Cookie", identity is null
            ? "auth_idp=a-session"
            : $"auth_idp=a-session; {RateLimitIdentity.CookieName}={identity}");
        return host.Client.SendAsync(request);
    }

    private static Task<string?> PersonOf(FirstPartyHost host, string token) =>
        host.Services.GetRequiredService<RateLimitIdentityVerifier>().PersonAsync(token);

    private static string? Header(HttpResponseMessage response, string name) =>
        SetCookies(response).SingleOrDefault(header => header.StartsWith(name + "=", StringComparison.Ordinal));

    /// <summary>The cookie's value in a Set-Cookie header.</summary>
    private static string Value(string header) => header[(header.IndexOf('=') + 1)..header.IndexOf(';')];

    /// <summary>A Set-Cookie header's attributes, lower-cased, in order, without its name and value.</summary>
    private static List<string> Attributes(string header) =>
        header.Split(';').Skip(1).Select(attribute => attribute.Trim().ToLowerInvariant()).ToList();

    private static bool NotMaxAge(string attribute) => !attribute.StartsWith("max-age=", StringComparison.Ordinal);

    /// <summary>
    /// The header's Max-Age is the time to <paramref name="ends"/> from the moment the cookie was written, which lies
    /// between <paramref name="before"/> the request was sent and <paramref name="after"/> its answer came (review of
    /// #231, R2-12); none for a browser-session cookie.
    /// </summary>
    private static void MaxAgeShouldBeUntil(string header, DateTime? ends, DateTime before, DateTime after, string because)
    {
        if (ends is { } end)
        {
            MaxAge(header).Should().BeInRange(SecondsUntil(end, after), SecondsUntil(end, before), because);
        }
        else
        {
            MaxAge(header).Should().BeNull("a browser-session cookie has none");
        }
    }

    /// <summary>Max-Age as the cookie writer counts it at <paramref name="now"/>: the seconds left, rounded up.</summary>
    private static int SecondsUntil(DateTime end, DateTime now) => (int)Math.Ceiling((end - now).TotalSeconds);

    /// <summary>The header's Max-Age in seconds, or null when it has none.</summary>
    private static int? MaxAge(string header) =>
        Attributes(header).SingleOrDefault(attribute => attribute.StartsWith("max-age=", StringComparison.Ordinal)) is { } maxAge
            ? int.Parse(maxAge["max-age=".Length..], System.Globalization.CultureInfo.InvariantCulture)
            : null;
}
