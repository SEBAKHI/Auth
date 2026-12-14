using System.Net;
using System.Text;
using System.Threading.RateLimiting;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Login;
using Auth.Application.Features.Authentication.SignInWithEmailCode;
using Auth.Application.Features.Authentication.StepUpTwoFactor;
using Auth.Domain.Errors;
using Auth.Shared.Http.ErrorContract;
using Auth.Shared.RateLimiting;
using Auth_API.Common;
using Auth_API.Common.Errors;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Authentication.FirstParty;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-326 B1 on the REAL controllers: the sign-in allowance wired as Program.cs wires it (its
/// middleware before the limiter, the "login" policy deferring to it, its result filter, the one
/// refusal writer), with the mediator standing in for the handlers. A stand-in handler does what
/// each real handler does with <c>ISignInAllowance</c> (its own tests show each one does it), so
/// what these tests assert is what a client receives, and what the log says.
/// </summary>
public sealed class SignInAllowanceEndpointTests
{
    private const string Login = "/api/v1/Auth/login";
    private const string EmailCodeSignIn = "/api/v1/Auth/email-code/sign-in";
    private const string ForgotPassword = "/api/v1/Auth/forgot-password";
    private const string StepUp = "/api/v1/auth/2fa/step-up";
    private const string RightPassword = "the right one";
    private const string PassedToken = "a token the check passes";

    private static readonly BotDefenseSettings CheckOff = new();

    private static readonly BotDefenseSettings CheckRunning = new()
    {
        Mode = BotDefenseMode.Monitor,
        SiteKey = "a-site-key",
        TurnstileSecret = "a-secret",
    };

    private static readonly Dictionary<string, Guid> Accounts = Enumerable.Range(1, 6)
        .ToDictionary(index => $"person{index}@example.com", _ => Guid.NewGuid());

    /// <summary>What a wrong password answers.</summary>
    private static readonly HttpStatusCode Failed = (HttpStatusCode)ErrorStatusMap.ToStatusCode(UserErrors.InvalidCredentials);

    private int _handled;

    #region T-B1: failures, not attempts

    [Fact]
    public async Task Login_AHundredSuccessesFromOneNetwork_AllPass_ThenTheTwentyFirstFailure_IsRefused()
    {
        await using var host = await StartAsync(CheckOff);

        // Five people, twenty sign-ins each: their own windows, full, and never the network's.
        foreach (var email in Accounts.Keys.Take(5))
        {
            for (var i = 0; i < 20; i++)
            {
                (await SignInAsync(host, email, RightPassword)).StatusCode.Should().Be(HttpStatusCode.OK, "a success gives its place back");
            }
        }

        // A sixth person, whose window is empty: the failures are the network's to count.
        for (var i = 0; i < 20; i++)
        {
            (await SignInAsync(host, "person6@example.com", "wrong")).StatusCode.Should().Be(Failed);
        }

        var refused = await SignInAsync(host, "person6@example.com", "wrong");
        await ShouldBeTheLimitersRefusalAsync(refused);
        Warnings(host).Should().ContainSingle(line => line.Contains("limiter login,") && line.Contains("client 203.0.113.7"));
        _handled.Should().Be(120, "the refused attempt never reached the handler");
    }

    [Fact]
    public async Task Login_TheCount_IsTheNetworksOwn_AnotherNetworkStillSignsIn()
    {
        await using var host = await StartAsync(CheckOff);
        for (var i = 0; i < 20; i++)
        {
            await SignInAsync(host, "person1@example.com", "wrong");
        }

        (await SignInAsync(host, "person1@example.com", "wrong")).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await SignInAsync(host, "person1@example.com", "wrong", address: "198.51.100.9")).StatusCode
            .Should().Be(Failed, "another network has its own allowance");
    }

    #endregion

    #region T-B2: attempts running

    [Fact]
    public async Task Login_FiftyWrongPasswordsAtOnce_AtMostTwentyReachTheHandler_TheRestAreRefusedBeforeIt()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = 0;
        await using var host = await StartAsync(CheckOff, (_, _) =>
        {
            Interlocked.Increment(ref arrived);
            return release.Task.ContinueWith(_ => (ErrorOr<LoginResponse>)UserErrors.InvalidCredentials);
        });

        var attempts = Enumerable.Range(0, 50).Select(_ => SignInAsync(host, "person1@example.com", "wrong")).ToList();

        // Each attempt is either held in the handler or already refused: nothing waits elsewhere.
        await WaitUntilAsync(() => attempts.Count(attempt => attempt.IsCompleted) + Volatile.Read(ref arrived) == 50);
        var reached = Volatile.Read(ref arrived);
        reached.Should().BeInRange(1, 20, "a place is held from arrival, so twenty attempts running fill the allowance");

        release.SetResult();
        var responses = await Task.WhenAll(attempts);

        responses.Count(response => response.StatusCode == HttpStatusCode.TooManyRequests).Should().Be(50 - reached,
            "every attempt the allowance had no room for was refused before the handler");
        responses.Count(response => response.StatusCode == Failed).Should().Be(reached);
    }

    #endregion

    #region T-B3: the marker, never the status

    [Fact]
    public async Task Login_A200WithoutTheMarker_CountsAsAFailure()
    {
        await using var host = await StartAsync(CheckOff, (_, _) => Task.FromResult((ErrorOr<LoginResponse>)FirstPartyHost.SignIn()));

        for (var i = 0; i < 20; i++)
        {
            (await SignInAsync(host, "person1@example.com", RightPassword)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await SignInAsync(host, "person1@example.com", RightPassword)).StatusCode
            .Should().Be(HttpStatusCode.TooManyRequests, "a success its handler did not mark gives nothing back");
    }

    [Fact]
    public async Task Login_ARefusalAfterARightSecret_GivesThePlaceBack()
    {
        await using var host = await StartAsync(CheckOff, (host, _) =>
        {
            host.SignInAllowanceOfTheRequest.SecretAccepted();
            return Task.FromResult((ErrorOr<LoginResponse>)UserErrors.EmailNotConfirmed);
        });

        for (var i = 0; i < 40; i++)
        {
            (await SignInAsync(host, "person1@example.com", RightPassword)).StatusCode
                .Should().Be(HttpStatusCode.Forbidden, "a refusal after a right password is no failure");
        }
    }

    [Fact]
    public async Task ForgotPassword_ItsAnswerNeverGivesItsPlaceBack()
    {
        await using var host = await StartAsync(CheckOff);
        host.Sender.Setup(s => s.Send(It.IsAny<Auth.Application.Features.Authentication.ForgotPassword.ForgotPasswordCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<Auth.Application.Features.Authentication.ForgotPassword.ForgotPasswordResponse>)new Auth.Application.Features.Authentication.ForgotPassword.ForgotPasswordResponse(DateTime.UtcNow, "p***@example.com"));

        for (var i = 0; i < 20; i++)
        {
            (await PostAsync(host, ForgotPassword, """{"email":"person1@example.com"}""")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await PostAsync(host, ForgotPassword, """{"email":"person1@example.com"}""")).StatusCode
            .Should().Be(HttpStatusCode.TooManyRequests, "it mails, so each request keeps its place, twenty a minute as before");
    }

    #endregion

    #region T-B4: a passed bot check above the allowance

    [Fact]
    public async Task Login_CheckRunning_AboveTheAllowance_OnlyAPassedCheckGoesOn_UpToTwice()
    {
        await using var host = await StartAsync(CheckRunning);
        for (var i = 0; i < 20; i++)
        {
            await SignInAsync(host, "person1@example.com", "wrong");
        }

        var unpassed = await SignInAsync(host, "person1@example.com", "wrong", botToken: "no pass");
        await ShouldBeTheLimitersRefusalAsync(unpassed);

        // The refused one kept its place: nineteen more passed failures reach twice the allowance.
        for (var i = 0; i < 19; i++)
        {
            (await SignInAsync(host, "person1@example.com", "wrong", botToken: PassedToken)).StatusCode
                .Should().Be(Failed, "a passed check carries the attempt above the allowance");
        }

        var beyond = await SignInAsync(host, "person1@example.com", "wrong", botToken: PassedToken);
        await ShouldBeTheLimitersRefusalAsync(beyond);
        Warnings(host).Count(line => line.Contains("limiter login,")).Should().Be(2);
    }

    [Fact]
    public async Task EmailCodeSignIn_CheckRunning_IsNotBotChecked_SoItIsRefusedAtTheAllowance()
    {
        await using var host = await StartAsync(CheckRunning);
        host.Sender.Setup(s => s.Send(It.IsAny<SignInWithEmailCodeCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<LoginResponse>)EmailVerificationErrors.InvalidOrExpiredOtp);

        for (var i = 0; i < 20; i++)
        {
            (await PostAsync(host, EmailCodeSignIn, """{"pendingId":"p","otp":"000000"}""")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        await ShouldBeTheLimitersRefusalAsync(await PostAsync(host, EmailCodeSignIn, """{"pendingId":"p","otp":"000000"}"""));
    }

    #endregion

    #region T-B5: each account's window

    [Fact]
    public async Task AnAccountsTwentyFirstSuccess_IsRefused_OnAnyPath_AnotherAccountGoesOn()
    {
        await using var host = await StartAsync(CheckOff);
        host.Sender.Setup(s => s.Send(It.IsAny<SignInWithEmailCodeCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<LoginResponse>> _, CancellationToken _) =>
            {
                // The code names person1's pending row; the handler asks the account before spending it.
                var allowance = host.SignInAllowanceOfTheRequest;
                allowance.SecretAccepted();
                return Task.FromResult(allowance.AccountRefusal(Accounts["person1@example.com"]) is { } refusal
                    ? (ErrorOr<LoginResponse>)refusal
                    : FirstPartyHost.SignIn());
            });

        for (var i = 0; i < 20; i++)
        {
            (await SignInAsync(host, "person1@example.com", RightPassword)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var byPassword = await SignInAsync(host, "person1@example.com", RightPassword);
        await ShouldBeTheLimitersRefusalAsync(byPassword);
        var byCode = await PostAsync(host, EmailCodeSignIn, """{"pendingId":"p","otp":"123456"}""");
        await ShouldBeTheLimitersRefusalAsync(byCode);
        Warnings(host).Count(line => line.Contains("limiter login/account,")).Should().Be(2);

        (await SignInAsync(host, "person2@example.com", RightPassword)).StatusCode.Should().Be(HttpStatusCode.OK, "another account's window is its own");
    }

    [Fact]
    public async Task AnUnknownAccount_IsNeverRefusedByAnAccountWindow()
    {
        await using var host = await StartAsync(CheckOff);

        for (var i = 0; i < 20; i++)
        {
            (await SignInAsync(host, "nobody@example.com", RightPassword)).StatusCode.Should().Be(Failed);
        }

        // The network's allowance refuses it, never a window of an account that does not exist.
        await ShouldBeTheLimitersRefusalAsync(await SignInAsync(host, "nobody@example.com", RightPassword));
        Warnings(host).Should().NotContain(line => line.Contains("login/account"));
    }

    #endregion

    #region T-B6 and T-B7 on the wire

    [Fact]
    public async Task ASlash48_FullOfFailures_RefusesEveryNetworkInIt_AndTheLogNamesTheLayer()
    {
        await using var host = await StartAsync(CheckOff);
        for (var network = 0; network < 50; network++)
        {
            for (var i = 0; i < 20; i++)
            {
                (await SignInAsync(host, "person1@example.com", "wrong", address: $"2001:db8:7:{network:x}::1")).StatusCode
                    .Should().Be(Failed);
            }
        }

        var refused = await SignInAsync(host, "person1@example.com", "wrong", address: "2001:db8:7:ff::1");
        await ShouldBeTheLimitersRefusalAsync(refused);
        Warnings(host).Should().Contain(line => line.Contains("limiter login/48,") && line.Contains("client 2001:db8:7:ff::/64"));
        (await SignInAsync(host, "person1@example.com", "wrong", address: "2001:db8:8::1")).StatusCode
            .Should().Be(Failed, "another /48 is not refused");
    }

    #endregion

    #region T-B8: the signed-in actions of the policy

    [Fact]
    public async Task ASignedInActionOfThePolicy_StillCountsEachAttemptOnItsPerson()
    {
        await using var host = await StartAsync(CheckOff);
        host.Sender.Setup(s => s.Send(It.IsAny<StepUpTwoFactorCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ErrorOr<Success>)TwoFactorErrors.ChallengeInvalid);
        var person = Guid.NewGuid();

        for (var i = 0; i < 20; i++)
        {
            (await PostAsync(host, StepUp, """{"code":"000000"}""", asUser: person)).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        }

        await ShouldBeTheLimitersRefusalAsync(await PostAsync(host, StepUp, """{"code":"000000"}""", asUser: person));
        (await PostAsync(host, StepUp, """{"code":"000000"}""", asUser: Guid.NewGuid())).StatusCode
            .Should().NotBe(HttpStatusCode.TooManyRequests, "another person behind the same address has their own window");
        (await SignInAsync(host, "person1@example.com", "wrong")).StatusCode
            .Should().Be(Failed, "a signed-in person's attempts take no place in the network's sign-in allowance");
    }

    #endregion

    #region Review round: refusals keep their place, and are one answer

    /// <summary>
    /// A right secret that a full account window refuses before it is spent keeps its place, as the
    /// limiter's own refusal never gave one back: sent again and again, it fills the network's
    /// allowance instead of costing the server without end.
    /// </summary>
    [Fact]
    public async Task ARefusalAfterTheLimiter_KeepsItsPlace_SoAnUnspentSecretCannotBeRepeatedWithoutLimit()
    {
        await using var host = await StartAsync(CheckOff);
        host.Sender.Setup(s => s.Send(It.IsAny<SignInWithEmailCodeCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<LoginResponse>> _, CancellationToken _) =>
            {
                var allowance = host.SignInAllowanceOfTheRequest;
                allowance.SecretAccepted();
                return Task.FromResult(allowance.AccountRefusal(Accounts["person1@example.com"]) is { } refusal
                    ? (ErrorOr<LoginResponse>)refusal
                    : FirstPartyHost.SignIn());
            });

        for (var i = 0; i < 20; i++)
        {
            (await SignInAsync(host, "person1@example.com", RightPassword, address: "198.51.100.30")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        for (var i = 0; i < 20; i++)
        {
            (await PostAsync(host, EmailCodeSignIn, """{"pendingId":"p","otp":"123456"}""")).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        }

        Warnings(host).Count(line => line.Contains("limiter login/account,")).Should().Be(20);
        (await SignInAsync(host, "person2@example.com", "wrong")).StatusCode
            .Should().Be(HttpStatusCode.TooManyRequests, "the twenty refused codes kept their places: the network's allowance is full");
        Warnings(host).Should().Contain(line => line.Contains("limiter login,") && line.Contains("client 203.0.113.7"));
    }

    /// <summary>T-B7 whole: the limiter's refusal and the two decided after it are one answer, header for header.</summary>
    [Fact]
    public async Task EveryRefusal_IsTheSameAnswer_HeaderForHeader()
    {
        await using var host = await StartAsync(CheckRunning);
        const string overAllowance = "203.0.113.10";
        for (var i = 0; i < 20; i++)
        {
            await SignInAsync(host, "person1@example.com", "wrong", address: overAllowance);
        }

        var byTheBotCheck = await SignInAsync(host, "person1@example.com", "wrong", address: overAllowance);
        for (var i = 0; i < 19; i++)
        {
            await SignInAsync(host, "person1@example.com", "wrong", address: overAllowance, botToken: PassedToken);
        }

        var byTheLimiter = await SignInAsync(host, "person1@example.com", "wrong", address: overAllowance, botToken: PassedToken);
        for (var i = 0; i < 20; i++)
        {
            await SignInAsync(host, "person2@example.com", RightPassword, address: "198.51.100.20");
        }

        var byTheAccountsWindow = await SignInAsync(host, "person2@example.com", RightPassword, address: "198.51.100.20");

        Warnings(host).Should().Contain(line => line.Contains("limiter login,") && line.Contains("client 203.0.113.10"))
            .And.Contain(line => line.Contains("limiter login/account,"));
        var expected = await AnswerOf(byTheLimiter);
        expected.Headers.Should().Contain("Retry-After: 60");
        (await AnswerOf(byTheBotCheck)).Should().BeEquivalentTo(expected, "refused above the allowance without a passed check");
        (await AnswerOf(byTheAccountsWindow)).Should().BeEquivalentTo(expected, "refused by the account's own window");
    }

    [Fact]
    public async Task ForgotPassword_CheckRunning_AboveTheAllowance_OnlyAPassedCheckGoesOn_UpToTwice()
    {
        await using var host = await StartAsync(CheckRunning);
        host.Sender.Setup(s => s.Send(It.IsAny<Auth.Application.Features.Authentication.ForgotPassword.ForgotPasswordCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<Auth.Application.Features.Authentication.ForgotPassword.ForgotPasswordResponse>> request, CancellationToken _) =>
            {
                // What BotDefenseBehavior does over the allowance; the handler never marks: it mails.
                var botCheck = host.SignInBotCheckOfTheRequest;
                return Task.FromResult(
                    botCheck.RequiresPassedCheck && ((Auth.Application.Features.Authentication.ForgotPassword.ForgotPasswordCommand)request).BotToken != PassedToken
                        ? (ErrorOr<Auth.Application.Features.Authentication.ForgotPassword.ForgotPasswordResponse>)botCheck.Refuse()
                        : new Auth.Application.Features.Authentication.ForgotPassword.ForgotPasswordResponse(DateTime.UtcNow, "p***@example.com"));
            });

        for (var i = 0; i < 20; i++)
        {
            (await PostAsync(host, ForgotPassword, """{"email":"person1@example.com"}""")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        await ShouldBeTheLimitersRefusalAsync(await PostAsync(host, ForgotPassword, """{"email":"person1@example.com"}"""));
        for (var i = 0; i < 19; i++)
        {
            (await PostAsync(host, ForgotPassword, $$"""{"email":"person1@example.com","botToken":"{{PassedToken}}"}""")).StatusCode
                .Should().Be(HttpStatusCode.OK, "a passed check carries the request above the allowance");
        }

        await ShouldBeTheLimitersRefusalAsync(await PostAsync(host, ForgotPassword, $$"""{"email":"person1@example.com","botToken":"{{PassedToken}}"}"""));
    }

    /// <summary>A refusal as a client sees it: status, headers (but the date), and the problem without its trace id.</summary>
    private static async Task<(int Status, List<string> Headers, string Body)> AnswerOf(HttpResponseMessage response)
    {
        var headers = response.Headers.Concat(response.Content.Headers)
            .Where(header => !string.Equals(header.Key, "Date", StringComparison.OrdinalIgnoreCase))
            .Select(header => $"{header.Key}: {string.Join(",", header.Value)}")
            .OrderBy(line => line, StringComparer.Ordinal)
            .ToList();
        var problem = System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        problem.Remove("traceId");
        return ((int)response.StatusCode, headers, problem.ToJsonString());
    }

    #endregion

    #region Host

    /// <summary>The API's "login" policy and rejection handler, as Program.cs registers them.</summary>
    private static void Policies(RateLimiterOptions options)
    {
        var wide = new RateLimitWideLayer();
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddPolicy("login", httpContext =>
            SignInAdmission.Of(httpContext) is { } signIn
                ? signIn.Partition(0)
                : RateLimitSubject.Caller(httpContext, RateLimitAddress.Parse(ClientIpResolver.Resolve(httpContext)))
                    .FixedWindow("v0:", wide, "login", () => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 20,
                        Window = TimeSpan.FromSeconds(60),
                        QueueLimit = 0
                    }));
        options.OnRejected = RateLimitRefusal.OnRejected;
    }

    /// <param name="settings">The bot check's settings.</param>
    /// <param name="login">
    /// The stand-in login handler; null uses the one that does what LoginCommandHandler does with the
    /// allowance: the account's window first, then the password, then the marker.
    /// </param>
    private async Task<FirstPartyHost> StartAsync(
        BotDefenseSettings settings,
        Func<FirstPartyHost, LoginCommand, Task<ErrorOr<LoginResponse>>>? login = null)
    {
        var host = await FirstPartyHost.StartAsync(
            [FirstPartyHost.ConsoleApp], cookieEnabled: false, configureRateLimiter: Policies, signInAllowance: settings);

        host.Sender.Setup(s => s.Send(It.IsAny<LoginCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<LoginResponse>> request, CancellationToken _) =>
            {
                Interlocked.Increment(ref _handled);
                var command = (LoginCommand)request;
                return login is not null ? login(host, command) : Task.FromResult(HandleLogin(host, command));
            });

        return host;
    }

    private static ErrorOr<LoginResponse> HandleLogin(FirstPartyHost host, LoginCommand command)
    {
        // What BotDefenseBehavior does over the allowance (its own tests run the real one).
        var botCheck = host.SignInBotCheckOfTheRequest;
        if (botCheck.RequiresPassedCheck && command.BotToken != PassedToken)
        {
            return botCheck.Refuse();
        }

        var allowance = host.SignInAllowanceOfTheRequest;
        if (!Accounts.TryGetValue(command.Email, out var account))
        {
            return UserErrors.InvalidCredentials;
        }

        if (allowance.AccountRefusal(account) is { } refusal)
        {
            return refusal;
        }

        if (command.Password != RightPassword)
        {
            return UserErrors.InvalidCredentials;
        }

        allowance.SecretAccepted();
        return FirstPartyHost.SignIn();
    }

    private static Task<HttpResponseMessage> SignInAsync(
        FirstPartyHost host, string email, string password, string address = "203.0.113.7", string? botToken = null) =>
        PostAsync(
            host,
            Login,
            System.Text.Json.JsonSerializer.Serialize(new { email, password, botToken }),
            address: address);

    private static Task<HttpResponseMessage> PostAsync(
        FirstPartyHost host, string path, string json, string address = "203.0.113.7", Guid? asUser = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("Origin", FirstPartyHost.ConsoleApp);
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", address);
        if (asUser is { } user)
        {
            request.Headers.TryAddWithoutValidation("X-Test-User", user.ToString());
        }

        return host.Client.SendAsync(request);
    }

    /// <summary>
    /// T-B7: the limiter's own refusal, whichever path decided it: the status, the error contract's
    /// transport code, the window's wait, and no body of the allowance's own.
    /// </summary>
    private static async Task ShouldBeTheLimitersRefusalAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        (await FirstPartyHost.ProblemCodeAsync(response)).Should().Be(TransportErrorCodes.RateLimited);
        response.Headers.TryGetValues("Retry-After", out var wait).Should().BeTrue();
        wait!.Single().Should().Be("60", "the window's length, as the window's own refusal says");
        FirstPartyHost.SetCookies(response).Should().BeEmpty("a refused attempt issues nothing");
    }

    private static IReadOnlyCollection<string> Warnings(FirstPartyHost host) =>
        host.Warnings.Where(line => line.StartsWith("Rate limit refused", StringComparison.Ordinal)).ToList();

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            DateTime.UtcNow.Should().BeBefore(deadline, "the condition should hold within ten seconds");
            await Task.Delay(10);
        }
    }

    #endregion
}
