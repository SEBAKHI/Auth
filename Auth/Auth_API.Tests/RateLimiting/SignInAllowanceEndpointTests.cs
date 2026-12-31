using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Threading.RateLimiting;
using Auth.Application.Behaviors;
using Auth.Application.Common.BotDefense;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Authentication.ExternalLogin;
using Auth.Application.Features.Authentication.ForgotPassword;
using Auth.Application.Features.Authentication.Login;
using Auth.Application.Features.Authentication.SignInWithEmailCode;
using Auth.Application.Features.Authentication.StepUpTwoFactor;
using Auth.Application.Features.Organizations.GetInvitationByToken;
using Auth.Application.Features.Passkeys.VerifyPasskeyAssertion;
using Auth.Application.Features.Users.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Primitives;
using Auth.Domain.ValueObjects;
using Auth.Shared.Http;
using Auth.Shared.Http.ErrorContract;
using Auth.Shared.RateLimiting;
using Auth_API.Common;
using Auth_API.Common.Errors;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Authentication.FirstParty;
using Auth_API.Tests.BotDefense;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-326 B1 on the REAL controllers: the sign-in allowance wired as Program.cs wires it (its
/// middleware before the limiter, the "login" policy deferring to it, its result filter, the one
/// refusal writer), with the mediator standing in for the handlers. A stand-in handler does what
/// each real handler does with <c>ISignInAllowance</c> (its own tests show each one does it); the
/// login and the reset run behind the real validation and the real bot check, over a stand-in
/// provider; the invitation preview and the external sign-in run their real handlers. So what
/// these tests assert is what a client receives, and what the log says.
/// </summary>
public sealed class SignInAllowanceEndpointTests
{
    private const string Login = "/api/v1/Auth/login";
    private const string EmailCodeSignIn = "/api/v1/Auth/email-code/sign-in";
    private const string ForgotPassword = "/api/v1/Auth/forgot-password";
    private const string StepUp = "/api/v1/auth/2fa/step-up";
    private const string PasskeySignIn = "/api/v1/auth/passkeys/assertion/verify";
    private const string ExternalSignIn = "/api/v1/Auth/external-login";
    private const string RightPassword = "the right one";
    private const string PassedToken = "a token the check passes";
    private const string RefusedToken = "a token the provider refuses";
    private const string LeavingToken = "a token whose caller leaves while the provider answers";
    private const string InvitationPreview = "/api/v1/Invitations/preview";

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

    #region OI-332 T9: the address a request proves

    private static readonly IPAddress Connection = IPAddress.Parse("192.0.2.10");

    private const string GatewayToken = "a-gateway-token";

    /// <summary>Callers that reach the API without the gateway: what, whether the check runs, whether the path is exempt.</summary>
    public static TheoryData<string, bool, bool> DirectCallers => new()
    {
        { "a server that holds the gateway token", true, false },
        { "a caller on an exempt path", true, true },
        { "any client where no gateway stands in front (Layout A)", false, false },
    };

    /// <summary>
    /// The regression OI-332 closes: a caller that writes its own X-Forwarded-For, without the gateway's
    /// proof, chose its network on every request and walked past the failure allowance. It is now counted,
    /// and its attempts recorded, on the address of its connection, whatever the gateway check says.
    /// Deliberate break: believe X-Forwarded-For without a proof (B1); red.
    /// </summary>
    [Theory]
    [MemberData(nameof(DirectCallers))]
    public async Task Login_ACallerThatStatesItsOwnAddress_IsCountedAndRecordedOnItsConnection(
        string who, bool validationEnabled, bool exempt)
    {
        var recorded = new ConcurrentQueue<string?>();
        await using var host = await StartAsync(
            CheckOff,
            (h, command) =>
            {
                recorded.Enqueue(command.IpAddress);
                return Task.FromResult(HandleLogin(h, command));
            },
            socket: Connection,
            gateway: new GatewaySettings
            {
                ValidationEnabled = validationEnabled,
                ExpectedToken = GatewayToken,
                ExemptPaths = exempt ? [Login] : ["/health"]
            });
        var token = validationEnabled && !exempt ? GatewayToken : null;

        for (var i = 1; i <= 20; i++)
        {
            (await StatedAddressSignInAsync(host, $"203.0.113.{i}", proven: false, token)).StatusCode.Should().Be(Failed, who);
        }

        await ShouldBeTheLimitersRefusalAsync(await StatedAddressSignInAsync(host, "203.0.113.99", proven: false, token));
        recorded.Should().HaveCount(20).And.OnlyContain(address => address == "192.0.2.10",
            "each attempt is recorded with the address of its connection, never the one it states");
        Warnings(host).Should().ContainSingle(line => line.Contains("limiter login,") && line.Contains("client 192.0.2.10"));
    }

    [Fact]
    public async Task Login_AnAddressTheGatewayProves_IsCountedAndRecordedOnIt()
    {
        var recorded = new ConcurrentQueue<string?>();
        await using var host = await StartAsync(
            CheckOff,
            (h, command) =>
            {
                recorded.Enqueue(command.IpAddress);
                return Task.FromResult(HandleLogin(h, command));
            },
            socket: Connection,
            gateway: new GatewaySettings { ValidationEnabled = true, ExpectedToken = GatewayToken, ExemptPaths = ["/health"] });

        for (var i = 0; i < 20; i++)
        {
            (await StatedAddressSignInAsync(host, "203.0.113.7", proven: true, GatewayToken)).StatusCode.Should().Be(Failed);
        }

        await ShouldBeTheLimitersRefusalAsync(await StatedAddressSignInAsync(host, "203.0.113.7", proven: true, GatewayToken));
        (await StatedAddressSignInAsync(host, "198.51.100.9", proven: true, GatewayToken)).StatusCode
            .Should().Be(Failed, "every client behind the gateway has its own allowance");
        recorded.Should().Equal(Enumerable.Repeat("203.0.113.7", 20).Append("198.51.100.9"));
    }

    /// <summary>A sign-in that states <paramref name="address"/>, with the gateway's proof or without.</summary>
    private static Task<HttpResponseMessage> StatedAddressSignInAsync(FirstPartyHost host, string address, bool proven, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Login)
        {
            Content = new StringContent(
                System.Text.Json.JsonSerializer.Serialize(new { email = "person1@example.com", password = "wrong" }),
                Encoding.UTF8,
                "application/json")
        };
        request.Headers.TryAddWithoutValidation("Origin", FirstPartyHost.ConsoleApp);
        if (proven)
        {
            request.ForwardedFor(address);
        }
        else
        {
            request.Headers.TryAddWithoutValidation(ForwardedForProof.CoveredHeaderName, address);
        }

        if (token is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Gateway-Token", token);
        }

        return host.Client.SendAsync(request);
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
        await using var host = await StartAsync(CheckOff, (host, command) =>
        {
            if (command.Password != RightPassword)
            {
                return Task.FromResult((ErrorOr<LoginResponse>)UserErrors.InvalidCredentials);
            }

            host.SignInAllowanceOfTheRequest.SecretAccepted(SignInProof.Account(Accounts[command.Email]));
            return Task.FromResult((ErrorOr<LoginResponse>)UserErrors.EmailNotConfirmed);
        });

        for (var i = 0; i < 20; i++)
        {
            (await SignInAsync(host, "person1@example.com", RightPassword)).StatusCode
                .Should().Be(HttpStatusCode.Forbidden, "a refusal after a right password is no failure");
        }

        // The twenty refusals gave their places back: the network's whole allowance is still there.
        for (var i = 0; i < 20; i++)
        {
            (await SignInAsync(host, "person2@example.com", "wrong")).StatusCode.Should().Be(Failed);
        }

        await ShouldBeTheLimitersRefusalAsync(await SignInAsync(host, "person2@example.com", "wrong"));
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
        Warnings(host).Should().ContainSingle(line => line.Contains("limiter login,"), "the first refusal of the minute is written");
        host.EndTheRefusalMinute();
        Warnings(host).Should().ContainSingle(line => line.StartsWith("Rate limit refused by limiter login: 1 more within a minute, client "),
            "the bot check's refusal and the limiter's are one kind, on one network");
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

    #region The account's window decides the give-back, and refuses nobody (the review's F1, in place of T-B5)

    [Fact]
    public async Task Login_TheTwentyFirstSuccessOfAnAccount_IsAnsweredAsItsHandlerAnswers_AndKeepsItsPlace()
    {
        await using var host = await StartAsync(CheckOff);

        for (var i = 0; i < 21; i++)
        {
            (await SignInAsync(host, "person1@example.com", RightPassword)).StatusCode
                .Should().Be(HttpStatusCode.OK, "no window refuses: the sign-in is answered as its handler answers");
        }

        // Another account from the same network still gives its place back.
        for (var i = 0; i < 20; i++)
        {
            (await SignInAsync(host, "person2@example.com", RightPassword)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        // The twenty-first success kept its place: the network's allowance is refused one failure earlier.
        for (var i = 0; i < 19; i++)
        {
            (await SignInAsync(host, "person3@example.com", "wrong")).StatusCode.Should().Be(Failed);
        }

        await ShouldBeTheLimitersRefusalAsync(await SignInAsync(host, "person3@example.com", "wrong"));
        Warnings(host).Should().ContainSingle(line => line.Contains("limiter login,"))
            .And.NotContain(line => line.Contains("login/account"));
    }

    [Fact]
    public async Task AcrossEntries_TwentyRightPasswords_ThenTheEmailedCodeOfTheSameAccount_GoesOn_AndKeepsItsPlace()
    {
        await using var host = await StartAsync(CheckOff);
        host.Sender.Setup(s => s.Send(It.IsAny<SignInWithEmailCodeCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<LoginResponse>> _, CancellationToken _) =>
            {
                // The code names person1's pending row and signs that account in.
                host.SignInAllowanceOfTheRequest.SecretAccepted(SignInProof.Account(Accounts["person1@example.com"]));
                return Task.FromResult((ErrorOr<LoginResponse>)FirstPartyHost.SignIn());
            });

        for (var i = 0; i < 20; i++)
        {
            (await SignInAsync(host, "person1@example.com", RightPassword, address: "198.51.100.30")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        for (var i = 0; i < 20; i++)
        {
            (await PostAsync(host, EmailCodeSignIn, """{"pendingId":"p","otp":"123456"}""")).StatusCode
                .Should().Be(HttpStatusCode.OK, "the account's window refuses no entry");
        }

        (await SignInAsync(host, "person2@example.com", "wrong")).StatusCode
            .Should().Be(HttpStatusCode.TooManyRequests, "each code past the window kept its place: the network's allowance is full");
        Warnings(host).Should().ContainSingle(line => line.Contains("limiter login,") && line.Contains("client 203.0.113.7"))
            .And.NotContain(line => line.Contains("login/account"));
    }

    [Fact]
    public async Task AStrangerFillsATwoStepAccountsWindow_TheOwnersPasskeyFromAnotherNetwork_StillSignsIn()
    {
        var owner = Accounts["person1@example.com"];
        await using var host = await StartAsync(CheckOff, (host, _) =>
        {
            // A two-step account: its right password is marked, then the second factor is asked.
            host.SignInAllowanceOfTheRequest.SecretAccepted(SignInProof.Account(owner));
            return Task.FromResult((ErrorOr<LoginResponse>)new LoginResponse { RequiresTwoFactor = true, TwoFactorChallengeToken = "a-challenge" });
        });
        PasskeySignInNames(host, owner);

        for (var i = 0; i < 20; i++)
        {
            (await SignInAsync(host, "person1@example.com", RightPassword, address: "203.0.113.50")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await PostAsync(host, PasskeySignIn, """{"credential":{"id":"x"}}""", address: "198.51.100.60")).StatusCode
            .Should().Be(HttpStatusCode.OK, "a stranger holding the password cannot shut the owner out of the passkey entry");
        Warnings(host).Should().BeEmpty();
    }

    [Fact]
    public async Task APasskeyOnlyAdministratorsWindowFullOfRightPasswords_StillLetsThePasskeyIn()
    {
        var administrator = Accounts["person1@example.com"];
        await using var host = await StartAsync(CheckOff, (host, _) =>
        {
            // The password is right, and the passkey-only rule refuses it after the mark.
            host.SignInAllowanceOfTheRequest.SecretAccepted(SignInProof.Account(administrator));
            return Task.FromResult((ErrorOr<LoginResponse>)AuthErrors.PasskeyRequired);
        });
        PasskeySignInNames(host, administrator);

        for (var i = 0; i < 20; i++)
        {
            var answered = await SignInAsync(host, "person1@example.com", RightPassword, address: "203.0.113.51");
            (await FirstPartyHost.ProblemCodeAsync(answered)).Should().Be(AuthErrors.PasskeyRequired.Code);
        }

        (await PostAsync(host, PasskeySignIn, """{"credential":{"id":"x"}}""", address: "198.51.100.61")).StatusCode
            .Should().Be(HttpStatusCode.OK);
        Warnings(host).Should().BeEmpty();
    }

    [Fact]
    public async Task FortyRightPasswordsOfOneAccountAtOnce_FromTwoSlash64s_AtMostTwentyGiveBack()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = 0;
        var account = Accounts["person1@example.com"];
        await using var host = await StartAsync(CheckOff, async (host, command) =>
        {
            var allowance = host.SignInAllowanceOfTheRequest;
            if (command.Password != RightPassword)
            {
                return UserErrors.InvalidCredentials;
            }

            // Every success waits until all forty have arrived, then marks.
            Interlocked.Increment(ref arrived);
            await release.Task;
            allowance.SecretAccepted(SignInProof.Account(account));
            return FirstPartyHost.SignIn();
        });

        const string first = "2001:db8:a:1::1";
        const string second = "2001:db8:a:2::1";
        var burst = Enumerable.Range(0, 40)
            .Select(i => SignInAsync(host, "person1@example.com", RightPassword, address: i % 2 == 0 ? first : second))
            .ToList();
        await WaitUntilAsync(() => Volatile.Read(ref arrived) == 40);
        release.SetResult();
        (await Task.WhenAll(burst)).Should().OnlyContain(response => response.StatusCode == HttpStatusCode.OK);

        // What the two networks still admit is their allowances less the successes that kept their place.
        var admitted = 0;
        foreach (var network in new[] { first, second })
        {
            while ((await SignInAsync(host, "person2@example.com", "wrong", address: network)).StatusCode == Failed)
            {
                admitted++;
            }
        }

        admitted.Should().Be(20, "one atomic take per success: twenty gave their place back, the other twenty kept it");
    }

    [Fact]
    public async Task AnUnknownAccount_NeverTouchesAnAccountWindow()
    {
        await using var host = await StartAsync(CheckOff);

        for (var i = 0; i < 20; i++)
        {
            (await SignInAsync(host, "nobody@example.com", RightPassword)).StatusCode.Should().Be(Failed);
        }

        // The network's allowance refuses it, and no request is answered or logged as an account's window.
        await ShouldBeTheLimitersRefusalAsync(await SignInAsync(host, "nobody@example.com", RightPassword));
        Warnings(host).Should().ContainSingle(line => line.Contains("limiter login,"))
            .And.NotContain(line => line.Contains("login/account"));
    }

    /// <summary>The passkey sign-in, as its ceremony marks: the passkey's owner named.</summary>
    private static void PasskeySignInNames(FirstPartyHost host, Guid owner) =>
        host.Sender.Setup(s => s.Send(It.IsAny<VerifyPasskeyAssertionCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<LoginResponse>> _, CancellationToken _) =>
            {
                host.SignInAllowanceOfTheRequest.SecretAccepted(SignInProof.Account(owner));
                return Task.FromResult((ErrorOr<LoginResponse>)FirstPartyHost.SignIn());
            });

    #endregion

    #region An account created from a provider's token keeps its place (the review's F2)

    [Fact]
    public async Task ExternalSignIn_AccountsCreatedFromOneNetwork_TheTwentyFirstIsTheLimitersRefusal()
    {
        await using var host = await StartAsync(CheckOff);
        var external = new ExternalSignIns();
        external.Arrange(host);

        for (var i = 1; i <= 20; i++)
        {
            (await ExternalSignInAsync(host, $"identity{i}")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        external.Created.Should().Be(20);
        await ShouldBeTheLimitersRefusalAsync(await ExternalSignInAsync(host, "identity21"));
        external.Created.Should().Be(20, "the refused one never reached the handler: each creation counted on the network");
    }

    private static Task<HttpResponseMessage> ExternalSignInAsync(FirstPartyHost host, string providerToken) =>
        PostAsync(
            host,
            ExternalSignIn,
            System.Text.Json.JsonSerializer.Serialize(new { provider = "google", idToken = providerToken, nonce = TestHelpers.IssuedExternalNonce }),
            cookie: $"{ExternalNonceCookie.Name}={TestHelpers.IssuedExternalNonceCookie}");

    /// <summary>
    /// The real external sign-in handler over stand-in stores, built around each request's own
    /// allowance: every provider token names a person at the provider, <c>{token}-id</c>, and an
    /// address, <c>{token}@example.com</c>, that no account has.
    /// </summary>
    private sealed class ExternalSignIns
    {
        private readonly Mock<IExternalAuthProviderFactory> _providers = new();
        private readonly Mock<IExternalAuthProvider> _provider = new();
        private readonly Mock<IUserRepository> _users = new();
        private readonly Mock<IPermissionRepository> _permissions = new();
        private readonly Mock<ILoginResponseBuilder> _sessions = new();
        private readonly Mock<IAccountDeletionTombstoneRepository> _tombstones = new();
        private readonly RegistrationSettings _registration;

        /// <param name="verifiedAddress">Whether the provider says it verified each address.</param>
        /// <param name="reserved">Whether each address is reserved forever (the never-recycle policy).</param>
        /// <param name="provisioning">Whether this server creates accounts from providers.</param>
        public ExternalSignIns(bool verifiedAddress = true, bool reserved = false, bool provisioning = true)
        {
            _registration = new RegistrationSettings { AllowExternalProvisioning = provisioning };
            _providers.Setup(f => f.GetProvider("google")).Returns(_provider.Object);
            _provider.Setup(p => p.ProviderName).Returns("google");
            _provider
                .Setup(p => p.ValidateTokenAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string token, string? _, CancellationToken _) =>
                    (ErrorOr<ExternalUserInfo>)new ExternalUserInfo($"{token}-id", $"{token}@example.com", "New", "Person", "New Person", null, verifiedAddress));
            _tombstones.Setup(r => r.ExistsByEmailHashAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(reserved);
            _users.Setup(r => r.CreateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()))
                .Callback(() => Created++)
                .ReturnsAsync((User user, CancellationToken _) => user);
            _permissions.Setup(r => r.GetUserEffectivePermissionsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
            _sessions
                .Setup(b => b.BuildAsync(It.IsAny<User>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<AuthenticationMethods>(), It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<bool>(), It.IsAny<Guid?>()))
                .ReturnsAsync(FirstPartyHost.SignIn());
        }

        /// <summary>How many accounts the handler created.</summary>
        public int Created { get; private set; }

        /// <summary>The host's external sign-ins, handled here with each request's own allowance.</summary>
        public void Arrange(FirstPartyHost host) =>
            host.Sender.Setup(s => s.Send(It.IsAny<ExternalLoginCommand>(), It.IsAny<CancellationToken>()))
                .Returns((IRequest<ErrorOr<LoginResponse>> request, CancellationToken cancellationToken) =>
                    Handler(host.SignInAllowanceOfTheRequest).Handle((ExternalLoginCommand)request, cancellationToken));

        private ExternalLoginCommandHandler Handler(ISignInAllowance allowance) => new(
            _providers.Object,
            new Mock<IUserExternalLoginRepository>().Object,
            _users.Object,
            _permissions.Object,
            new Mock<IAccountDeletionRequestRepository>().Object,
            new IdentifierReservationGuard(_tombstones.Object, new Mock<IIdentifierHasher>().Object),
            [],
            new Mock<IPerUserCryptoService>().Object,
            new Mock<IExternalAvatarImporter>().Object,
            new Mock<IPersonalOrganizationCreator>().Object,
            new Mock<IPendingRegistrationConsumer>().Object,
            _sessions.Object,
            new Mock<ITwoFactorChallengeService>().Object,
            TestHelpers.CreateExternalNonceGuard(),
            new Mock<IDomainEventDispatcher>().Object,
            new Mock<ILoginAttemptRepository>().Object,
            TestHelpers.CreateAccountLockout(_users.Object),
            TestHelpers.PasskeyOnlyAdministratorRuleOff(),
            TestHelpers.CreateOptions(_registration),
            allowance,
            NullLogger<ExternalLoginCommandHandler>.Instance);
    }

    #endregion

    #region Every success takes from the window of what it proved (deviation 470 (b))

    /// <summary>
    /// One of the six exits whose success named nothing before deviation 470 (b): how a test arranges
    /// its handler on the host, how it sends a request carrying a given secret, and what that answers.
    /// </summary>
    private sealed record SecretExit(
        Action<FirstPartyHost> Arrange, Func<FirstPartyHost, string, Task<HttpResponseMessage>> Send, HttpStatusCode Answer);

    /// <summary>
    /// The six exits. The invitation preview and the provider's three run their real handlers; the
    /// emailed code's two run a stand-in that marks what its handler marks there, the pending row its
    /// code matched (the handler's own tests show it).
    /// </summary>
    private static readonly Dictionary<string, SecretExit> SixExits = new()
    {
        ["the invitation preview"] = new(
            host => new InvitationPreviews().Arrange(host),
            PreviewAsync,
            HttpStatusCode.OK),
        ["the emailed code, a refusal of its address"] = new(
            host => EmailCodeStandIn(host, () => UserErrors.SelfRegistrationClosed),
            EmailCodeSignInAsync,
            StatusOf(UserErrors.SelfRegistrationClosed)),
        ["the emailed code, the sign-up step"] = new(
            host => EmailCodeStandIn(host, SignUpStep),
            EmailCodeSignInAsync,
            HttpStatusCode.OK),
        ["a provider, an address it has not verified"] = new(
            host => new ExternalSignIns(verifiedAddress: false).Arrange(host),
            ExternalSignInAsync,
            StatusOf(ExternalAuthErrors.EmailNotVerifiedByProvider)),
        ["a provider, an address reserved forever"] = new(
            host => new ExternalSignIns(reserved: true).Arrange(host),
            ExternalSignInAsync,
            StatusOf(UserErrors.DuplicateEmail("reserved@example.com"))),
        ["a provider, a server that creates no accounts from providers"] = new(
            host => new ExternalSignIns(provisioning: false).Arrange(host),
            ExternalSignInAsync,
            StatusOf(UserErrors.ExternalRegistrationClosed)),
    };

    public static TheoryData<string> SixExitNames => new(SixExits.Keys);

    [Theory]
    [MemberData(nameof(SixExitNames))]
    public async Task TheTwentyFirstSuccessOfOneSecret_KeepsItsPlace_AnotherSecretOfItsKindStillGivesBack(string exit)
    {
        var (arrange, send, answer) = SixExits[exit];
        await using var host = await StartAsync(CheckOff);
        arrange(host);

        for (var i = 0; i < 21; i++)
        {
            (await send(host, "secret-a")).StatusCode.Should().Be(answer, "no window refuses: each is answered as its handler answers");
        }

        for (var i = 0; i < 20; i++)
        {
            (await send(host, "secret-b")).StatusCode.Should().Be(answer, "another secret of the same kind has a window of its own");
        }

        // The twenty-first success of the first secret kept its place: the network is refused one failure earlier.
        for (var i = 0; i < 19; i++)
        {
            (await SignInAsync(host, "person3@example.com", "wrong")).StatusCode.Should().Be(Failed);
        }

        await ShouldBeTheLimitersRefusalAsync(await SignInAsync(host, "person3@example.com", "wrong"));
    }

    [Fact]
    public async Task AnOfficeOpensTwentyFiveInvitations_AllGiveBack_AndItsNetworkKeepsItsWholeAllowance()
    {
        await using var host = await StartAsync(CheckOff);
        new InvitationPreviews().Arrange(host);

        for (var i = 1; i <= 25; i++)
        {
            (await PreviewAsync(host, $"invitation-{i}")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        await ShouldStillHaveItsWholeAllowanceAsync(host);
    }

    [Fact]
    public async Task TwentyFiveSignUpsByEmailedCode_AllGiveBack_AndTheirNetworkKeepsItsWholeAllowance()
    {
        await using var host = await StartAsync(CheckOff);
        EmailCodeStandIn(host, SignUpStep);

        for (var i = 1; i <= 25; i++)
        {
            (await EmailCodeSignInAsync(host, $"pending-{i}")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        await ShouldStillHaveItsWholeAllowanceAsync(host);
    }

    /// <summary>Twenty failures from the network are answered as failures; the twenty-first is refused.</summary>
    private static async Task ShouldStillHaveItsWholeAllowanceAsync(FirstPartyHost host)
    {
        for (var i = 0; i < 20; i++)
        {
            (await SignInAsync(host, "person3@example.com", "wrong")).StatusCode.Should().Be(Failed, "the network's allowance is whole");
        }

        await ShouldBeTheLimitersRefusalAsync(await SignInAsync(host, "person3@example.com", "wrong"));
    }

    private static ErrorOr<LoginResponse> SignUpStep() =>
        new LoginResponse { NextStep = EmailCodeNextStep.CompleteAccount(passwordRequired: false, nameRequired: false) };

    /// <summary>
    /// The emailed code's two exits that name no account, as its handler marks them: each pending id
    /// is one row, the same row every time, and the code matched it.
    /// </summary>
    private static void EmailCodeStandIn(FirstPartyHost host, Func<ErrorOr<LoginResponse>> answer)
    {
        var rows = new ConcurrentDictionary<string, Guid>();
        host.Sender.Setup(s => s.Send(It.IsAny<SignInWithEmailCodeCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<LoginResponse>> request, CancellationToken _) =>
            {
                var row = rows.GetOrAdd(((SignInWithEmailCodeCommand)request).PendingId, _ => Guid.NewGuid());
                host.SignInAllowanceOfTheRequest.SecretAccepted(SignInProof.EmailCode(row));
                return Task.FromResult(answer());
            });
    }

    private static Task<HttpResponseMessage> EmailCodeSignInAsync(FirstPartyHost host, string pendingId) =>
        PostAsync(host, EmailCodeSignIn, $$"""{"pendingId":"{{pendingId}}","otp":"123456"}""");

    /// <summary>
    /// The real invitation preview over stand-in stores: each token names an invitation of its own,
    /// the same one every time.
    /// </summary>
    private sealed class InvitationPreviews
    {
        private readonly Mock<IOrganizationRepository> _organizations = new();
        private readonly ConcurrentDictionary<CredentialHashCandidates, OrganizationInvitation> _invitations = new();

        public InvitationPreviews() =>
            _organizations
                .Setup(r => r.GetInvitationByTokenHashAsync(It.IsAny<CredentialHashCandidates>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((CredentialHashCandidates token, CancellationToken _) =>
                    _invitations.GetOrAdd(token, _ => TestHelpers.CreateOrganizationInvitation(email: "invited@example.com")));

        /// <summary>The host's invitation previews, handled here with each request's own allowance.</summary>
        public void Arrange(FirstPartyHost host) =>
            host.Sender.Setup(s => s.Send(It.IsAny<GetInvitationByTokenQuery>(), It.IsAny<CancellationToken>()))
                .Returns((IRequest<ErrorOr<InvitationPreviewDto>> request, CancellationToken cancellationToken) =>
                    new GetInvitationByTokenQueryHandler(
                            _organizations.Object,
                            new Mock<IUserRepository>().Object,
                            new Mock<IRoleRepository>().Object,
                            new Mock<IApplicationRepository>().Object,
                            new FakeCredentialHasher(),
                            new Mock<IImageUrlComposer>().Object,
                            host.SignInAllowanceOfTheRequest,
                            NullLogger<GetInvitationByTokenQueryHandler>.Instance)
                        .Handle((GetInvitationByTokenQuery)request, cancellationToken));
    }

    #endregion

    #region Above the allowance, only what the provider was asked about counts (deviation 471 (b))

    [Fact]
    public async Task AboveTheAllowance_RequestsTheProviderNeverSaw_NeverCount_ThenAPassedRightSignInGoesOn()
    {
        await using var host = await StartAsync(CheckRunning);
        await SpendTheAllowanceAsync(host);

        for (var i = 0; i < 25; i++)
        {
            await ShouldBeTheLimitersRefusalAsync(await SignInAsync(host, "person1@example.com", RightPassword));
        }

        for (var i = 0; i < 3; i++)
        {
            (await SignInAsync(host, "person1@example.com", "", botToken: PassedToken)).StatusCode
                .Should().Be(HttpStatusCode.BadRequest, "validation refuses an empty password before the check asks anyone");
        }

        for (var i = 0; i < 2; i++)
        {
            (await PostAsync(host, Login, """{"email":""")).StatusCode
                .Should().Be(HttpStatusCode.BadRequest, "a body that does not parse never reaches the check");
        }

        (await SignInAsync(host, "person1@example.com", RightPassword, botToken: PassedToken)).StatusCode
            .Should().Be(HttpStatusCode.OK, "none of the thirty cost the network anything: its second allowance is whole");
    }

    [Fact]
    public async Task AboveTheAllowance_TokensTheProviderRefused_EachCount_TheTwentyFirstIsTheLimitersRefusal()
    {
        await using var host = await StartAsync(CheckRunning);
        await SpendTheAllowanceAsync(host);

        for (var i = 0; i < 20; i++)
        {
            await ShouldBeTheLimitersRefusalAsync(await SignInAsync(host, "person1@example.com", RightPassword, botToken: RefusedToken));
        }

        await ShouldBeTheLimitersRefusalAsync(await SignInAsync(host, "person1@example.com", RightPassword, botToken: PassedToken));
        Volatile.Read(ref _handled).Should().Be(40, "the last one, a passed check, was refused by the limiter before any handler: the second allowance was spent");
    }

    [Fact]
    public async Task AboveTheAllowance_APassedCheckWithAWrongPassword_Counts()
    {
        await using var host = await StartAsync(CheckRunning);
        await SpendTheAllowanceAsync(host);

        for (var i = 0; i < 20; i++)
        {
            (await SignInAsync(host, "person1@example.com", "wrong", botToken: PassedToken)).StatusCode.Should().Be(Failed);
        }

        await ShouldBeTheLimitersRefusalAsync(await SignInAsync(host, "person1@example.com", RightPassword, botToken: PassedToken));
    }

    /// <summary>
    /// Round 4 (R4-1): a caller who leaves while the provider is answering counts as asked, so leaving
    /// mid-call costs its network what waiting for the answer would.
    /// </summary>
    [Fact]
    public async Task AboveTheAllowance_CallersWhoLeaveWhileTheProviderAnswers_EachCount_ThenAPassedRightSignInIsRefused()
    {
        await using var host = await StartAsync(CheckRunning);
        await SpendTheAllowanceAsync(host);

        for (var i = 0; i < 20; i++)
        {
            using var caller = new CancellationTokenSource();
            var answering = _provider.NextLeavingCall();
            var sending = SignInAsync(host, "person1@example.com", RightPassword, botToken: LeavingToken, cancellation: caller.Token);
            await answering.WaitAsync(TimeSpan.FromSeconds(10));
            await caller.CancelAsync();
            await FluentActions.Awaiting(() => sending).Should().ThrowAsync<OperationCanceledException>("the caller went away");
        }

        // Every request has left the pipeline, its place settled: the twenty spent, then the twenty who left.
        await WaitUntilAsync(() => Volatile.Read(ref _ended) == 40);

        await ShouldBeTheLimitersRefusalAsync(await SignInAsync(host, "person1@example.com", RightPassword, botToken: PassedToken));
        Volatile.Read(ref _handled).Should().Be(40, "the passed one was refused before any handler: the twenty who left spent the second allowance");
    }

    /// <summary>Twenty wrong passwords from the network, without a token: its allowance spent, its second one whole.</summary>
    private static async Task SpendTheAllowanceAsync(FirstPartyHost host)
    {
        for (var i = 0; i < 20; i++)
        {
            (await SignInAsync(host, "person2@example.com", "wrong")).StatusCode.Should().Be(Failed);
        }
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

    /// <summary>T-B7 whole: the limiter's refusal and the bot check's, decided after it, are one answer, header for header.</summary>
    [Fact]
    public async Task EveryRefusal_IsTheSameAnswer_HeaderForHeader()
    {
        await using var host = await StartAsync(CheckRunning);
        const string overAllowance = "203.0.113.10";
        for (var i = 0; i < 20; i++)
        {
            await SignInAsync(host, "person1@example.com", "wrong", address: overAllowance);
        }

        // A token the provider refused: asked about, so it counts (deviation 471 (b)).
        var byTheBotCheck = await SignInAsync(host, "person1@example.com", "wrong", address: overAllowance, botToken: RefusedToken);
        for (var i = 0; i < 19; i++)
        {
            await SignInAsync(host, "person1@example.com", "wrong", address: overAllowance, botToken: PassedToken);
        }

        var byTheLimiter = await SignInAsync(host, "person1@example.com", "wrong", address: overAllowance, botToken: PassedToken);

        Warnings(host).Should().Contain(line => line.Contains("limiter login,") && line.Contains("client 203.0.113.10"));
        var expected = await AnswerOf(byTheLimiter);
        expected.Headers.Should().Contain("Retry-After: 60");
        (await AnswerOf(byTheBotCheck)).Should().BeEquivalentTo(expected, "refused above the allowance without a passed check");
    }

    [Fact]
    public async Task ForgotPassword_CheckRunning_AboveTheAllowance_OnlyAPassedCheckGoesOn_UpToTwice()
    {
        await using var host = await StartAsync(CheckRunning);
        host.Sender.Setup(s => s.Send(It.IsAny<ForgotPasswordCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<ForgotPasswordResponse>> request, CancellationToken cancellationToken) =>
                // The handler never marks: it mails.
                ThroughThePipelineAsync(host, (ForgotPasswordCommand)request, new ForgotPasswordCommandValidator(), () =>
                    Task.FromResult((ErrorOr<ForgotPasswordResponse>)new ForgotPasswordResponse(DateTime.UtcNow, "p***@example.com")),
                    cancellationToken));

        for (var i = 0; i < 20; i++)
        {
            (await PostAsync(host, ForgotPassword, """{"email":"person1@example.com"}""")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        // A token the provider refused: asked about, so it counts (deviation 471 (b)).
        await ShouldBeTheLimitersRefusalAsync(await PostAsync(host, ForgotPassword, $$"""{"email":"person1@example.com","botToken":"{{RefusedToken}}"}"""));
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
                : RateLimitSubject.Caller(httpContext, RateLimitAddress.Parse(httpContext.ResolveClientAddress().Address))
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
    /// allowance: the password, then the marker naming the account. Either runs behind the real
    /// validation and bot check (<see cref="ThroughThePipelineAsync{TRequest, TResponse}"/>).
    /// </param>
    private async Task<FirstPartyHost> StartAsync(
        BotDefenseSettings settings,
        Func<FirstPartyHost, LoginCommand, Task<ErrorOr<LoginResponse>>>? login = null,
        IPAddress? socket = null,
        GatewaySettings? gateway = null)
    {
        _botDefense = settings;
        var host = await FirstPartyHost.StartAsync(
            [FirstPartyHost.ConsoleApp], cookieEnabled: false, configureRateLimiter: Policies, signInAllowance: settings,
            socket: socket, gateway: gateway);

        host.Sender.Setup(s => s.Send(It.IsAny<LoginCommand>(), It.IsAny<CancellationToken>()))
            .Returns(async (IRequest<ErrorOr<LoginResponse>> request, CancellationToken cancellationToken) =>
            {
                Interlocked.Increment(ref _handled);
                var command = (LoginCommand)request;
                try
                {
                    return await ThroughThePipelineAsync(host, command, new LoginCommandValidator(), () =>
                        login is not null ? login(host, command) : Task.FromResult(HandleLogin(host, command)), cancellationToken);
                }
                finally
                {
                    Interlocked.Increment(ref _ended);
                }
            });

        return host;
    }

    private static ErrorOr<LoginResponse> HandleLogin(FirstPartyHost host, LoginCommand command)
    {
        if (!Accounts.TryGetValue(command.Email, out var account) || command.Password != RightPassword)
        {
            return UserErrors.InvalidCredentials;
        }

        host.SignInAllowanceOfTheRequest.SecretAccepted(SignInProof.Account(account));
        return FirstPartyHost.SignIn();
    }

    /// <summary>The bot check's settings of the running host.</summary>
    private BotDefenseSettings _botDefense = CheckOff;

    /// <summary>
    /// What runs before a bot-checked handler, in Program.cs's order (pinned by
    /// BotDefenseSurfaceGuardTests): the real validation, then the real bot check over
    /// <see cref="StandInProvider"/>, which tells the request's allowance whether its provider was
    /// asked; then <paramref name="handler"/>. The request's own cancellation goes all the way down,
    /// as the mediator carries it.
    /// </summary>
    private Task<ErrorOr<TResponse>> ThroughThePipelineAsync<TRequest, TResponse>(
        FirstPartyHost host,
        TRequest request,
        FluentValidation.IValidator<TRequest> validator,
        Func<Task<ErrorOr<TResponse>>> handler,
        CancellationToken cancellationToken)
        where TRequest : IRequest<ErrorOr<TResponse>>
    {
        var botCheck = new BotDefenseBehavior<TRequest, ErrorOr<TResponse>>(
            TestHelpers.CreateOptions(_botDefense),
            _provider,
            new BotDefenseFailurePolicy(new CountingAllowance(permits: int.MaxValue)),
            new RecordingVerdicts(),
            host.SignInBotCheckOfTheRequest);
        var validation = new ValidationBehavior<TRequest, ErrorOr<TResponse>>([validator]);
        return validation.Handle(request, _ => botCheck.Handle(request, _ => handler(), cancellationToken), cancellationToken);
    }

    /// <summary>The test's provider, shared by every request of its host.</summary>
    private readonly StandInProvider _provider = new();

    /// <summary>How many login requests have left the pipeline, answered or not.</summary>
    private int _ended;

    /// <summary>
    /// The verdicts a provider reaches, as the real verifier reports them: no token is Missing without
    /// a call; <see cref="PassedToken"/> passes, and any other token is refused, each after one call.
    /// While it answers <see cref="LeavingToken"/>, it waits for the request's own cancellation and
    /// throws it, as the siteverify client rethrows a caller who went away.
    /// </summary>
    private sealed class StandInProvider : IBotDefenseVerifier
    {
        private TaskCompletionSource _answering = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes once the provider is answering the next request that carries <see cref="LeavingToken"/>.</summary>
        public Task NextLeavingCall()
        {
            _answering = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _answering.Task;
        }

        public async Task<BotDefenseVerdict> VerifyAsync(string? token, string action, CancellationToken cancellationToken)
        {
            if (token == LeavingToken)
            {
                _answering.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
                throw new InvalidOperationException("The caller never went away: the host did not carry its cancellation.");
            }

            return string.IsNullOrEmpty(token)
                ? BotDefenseVerdict.Local(BotDefenseVerdictKind.Missing)
                : token == PassedToken
                    ? new BotDefenseVerdict(BotDefenseVerdictKind.Passed, [], Attempts: 1)
                    : new BotDefenseVerdict(BotDefenseVerdictKind.Rejected, ["invalid-input-response"], Attempts: 1);
        }
    }

    private static Task<HttpResponseMessage> SignInAsync(
        FirstPartyHost host,
        string email,
        string password,
        string address = "203.0.113.7",
        string? botToken = null,
        CancellationToken cancellation = default) =>
        PostAsync(
            host,
            Login,
            System.Text.Json.JsonSerializer.Serialize(new { email, password, botToken }),
            address: address,
            cancellation: cancellation);

    private static Task<HttpResponseMessage> PostAsync(
        FirstPartyHost host,
        string path,
        string json,
        string address = "203.0.113.7",
        Guid? asUser = null,
        string? cookie = null,
        CancellationToken cancellation = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("Origin", FirstPartyHost.ConsoleApp);
        request.ForwardedFor(address);
        if (asUser is { } user)
        {
            request.Headers.TryAddWithoutValidation("X-Test-User", user.ToString());
        }

        if (cookie is not null)
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        return host.Client.SendAsync(request, cancellation);
    }

    private static Task<HttpResponseMessage> PreviewAsync(FirstPartyHost host, string invitationToken) =>
        PostAsync(host, InvitationPreview, System.Text.Json.JsonSerializer.Serialize(new { token = invitationToken }));

    /// <summary>What the error contract answers for <paramref name="error"/>.</summary>
    private static HttpStatusCode StatusOf(Error error) => (HttpStatusCode)ErrorStatusMap.ToStatusCode(error);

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
