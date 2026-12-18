using System.Collections;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Login;
using Auth.Application.Features.Authentication.SignInWithEmailCode;
using Auth.Application.Features.Passkeys.PasskeyLookup;
using Auth.Application.Features.Passkeys.VerifyPasskeyAssertion;
using Auth.Application.Interfaces;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Shared.Http.ErrorContract;
using Auth.Shared.RateLimiting;
using Auth_API.Common;
using Auth_API.Common.RateLimiting;
using Auth_API.Tests.Authentication.FirstParty;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-326 B2 (T-C5, T-C8) on the REAL controllers: the passkey lookup's allowance wired as
/// Program.cs wires it (its middleware before the limiter, right after the sign-in allowance's;
/// the "passkey-lookup" policy deferring to it; the one refusal writer), the REAL lookup handler
/// over a repository that knows which addresses have an account, and stand-ins for the three
/// sign-ins that mark what each real handler marks, the account (each handler's own tests show
/// it). What is asserted is what a client receives, what the log says, and what the allowance
/// remembers.
/// </summary>
public sealed class PasskeyLookupAllowanceEndpointTests
{
    private const string Lookup = "/api/v1/auth/passkeys/lookup";
    private const string Login = "/api/v1/Auth/login";
    private const string PasskeySignIn = "/api/v1/auth/passkeys/assertion/verify";
    private const string EmailCodeSignIn = "/api/v1/Auth/email-code/sign-in";
    private const string RightPassword = "the right one";

    /// <summary>An office's IPv6 network; its /64 is the network every count here is on.</summary>
    private const string Office = "2001:db8:7:1::10";

    /// <summary>The addresses that have an account; no other address has one.</summary>
    private static readonly Dictionary<string, Guid> Accounts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["person1@example.com"] = Guid.NewGuid(),
        ["person2@example.com"] = Guid.NewGuid(),
        ["person3@example.com"] = Guid.NewGuid(),
    };

    /// <summary>
    /// Each sign-in method gives back on its own (review round 2, R2-2): 25 lookups at a limit of 20,
    /// each followed by a sign-in by one method only, all pass.
    /// </summary>
    [Theory]
    [InlineData("password")]
    [InlineData("passkey")]
    [InlineData("emailed code")]
    public async Task LookupsThatTheirAccountsSignInFollows_AllPass_PastTwenty_ByEachMethodAlone(string method)
    {
        await using var host = await StartAsync();
        var people = Accounts.Keys.ToList();

        for (var i = 0; i < 25; i++)
        {
            var email = people[i % people.Count];
            (await LookUpAsync(host, email)).StatusCode.Should().Be(HttpStatusCode.OK,
                "lookup {0} of 25, at a limit of 20: each lookup before it was answered by a sign-in ({1})", i + 1, method);

            var signIn = method switch
            {
                "password" => await PasswordSignInAsync(host, email),
                "passkey" => await PasskeySignInAsync(host, email),
                _ => await EmailCodeSignInAsync(host, email),
            };
            signIn.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        Warnings(host).Should().BeEmpty();
    }

    [Fact]
    public async Task TwentyLookupsThatNoSignInFollowed_TheTwentyFirstIsTheLimitersRefusal_NamingItsPolicy()
    {
        await using var host = await StartAsync();
        for (var i = 0; i < 20; i++)
        {
            (await LookUpAsync(host, "person1@example.com")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        await ShouldBeTheLimitersRefusalAsync(await LookUpAsync(host, "person1@example.com"));

        Warnings(host).Should().ContainSingle(line => line.Contains("limiter passkey-lookup,") && line.Contains("client 2001:db8:7:1::/64"))
            .Which.Should().NotContainEquivalentOf("person1", "the line names the network, never the address asked about");
    }

    /// <summary>T-C8: the lookup's refusal is the limiter's one answer, the sign-in allowance's, header for header.</summary>
    [Fact]
    public async Task TheLookupsRefusal_IsTheSignInAllowancesAnswer_HeaderForHeader()
    {
        await using var host = await StartAsync();
        for (var i = 0; i < 20; i++)
        {
            await LookUpAsync(host, "nobody@example.com");
            await PasswordSignInAsync(host, "person1@example.com", password: "wrong");
        }

        var lookup = await AnswerOf(await LookUpAsync(host, "nobody@example.com"));
        var signIn = await AnswerOf(await PasswordSignInAsync(host, "person1@example.com", password: "wrong"));

        signIn.Status.Should().Be(429);
        lookup.Should().BeEquivalentTo(signIn, "one refusal, whichever allowance ran out");
        lookup.Headers.Should().Contain("Retry-After: 60");
    }

    [Fact]
    public async Task ALookupOfAnAddressNoAccountHas_NeverGetsItsPlaceBack()
    {
        await using var host = await StartAsync();
        for (var i = 0; i < 20; i++)
        {
            (await LookUpAsync(host, $"stranger{i}@example.com")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await PasswordSignInAsync(host, "person1@example.com")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PasskeySignInAsync(host, "person2@example.com")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await EmailCodeSignInAsync(host, "person3@example.com")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await LookUpAsync(host, "stranger@example.com")).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task ASignInFromAnotherSlash64_OrOfAnotherAccount_GivesNothingBack()
    {
        await using var host = await StartAsync();
        for (var i = 0; i < 20; i++)
        {
            await LookUpAsync(host, "person1@example.com");
        }

        (await PasswordSignInAsync(host, "person1@example.com", address: "2001:db8:7:2::10")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PasswordSignInAsync(host, "person2@example.com")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await LookUpAsync(host, "person1@example.com")).StatusCode.Should().Be(HttpStatusCode.TooManyRequests,
            "a sign-in of that account from another /64, or of another account from the office, answers none of the office's lookups of it");

        (await PasskeySignInAsync(host, "person1@example.com")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await LookUpAsync(host, "person1@example.com")).StatusCode.Should().Be(HttpStatusCode.OK, "the account's own sign-in, from the office, answered one");
    }

    /// <summary>
    /// Review round (finding 2; R4-1's lesson): a lookup whose page gives up while its address is
    /// being read still names the account, so that account's sign-in from the same network gives the
    /// place back. The read never takes the caller's cancellation.
    /// </summary>
    [Fact]
    public async Task ALookupWhoseCallerLeavesDuringTheRead_IsStillAnsweredByItsAccountsSignIn()
    {
        const string leaving = "person1@example.com";
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await StartAsync(
            beforeRead: async (email, cancellationToken) =>
            {
                if (email == leaving)
                {
                    // A slow read, which ends early only when it is handed the caller's cancellation.
                    reading.TrySetResult();
                    await release.Task.WaitAsync(cancellationToken);
                }
            },
            afterHandle: email =>
            {
                if (email == leaving)
                {
                    handled.TrySetResult();
                }
            });

        for (var i = 0; i < 19; i++)
        {
            (await LookUpAsync(host, "nobody@example.com")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var leaves = new CancellationTokenSource();
        var lookup = LookUpAsync(host, leaving, cancellation: leaves.Token);
        await reading.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // The page gives up while the address is read; then the read finishes. The test server ends
        // the page's call once the request ends, so the read is released before that call is awaited.
        await leaves.CancelAsync();
        release.SetResult();
        await handled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await FluentActions.Awaiting(() => lookup.WaitAsync(TimeSpan.FromSeconds(10)))
            .Should().ThrowAsync<OperationCanceledException>("the page gave up waiting");

        (await PasswordSignInAsync(host, leaving)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await LookUpAsync(host, "nobody@example.com")).StatusCode.Should().Be(HttpStatusCode.OK,
            "the sign-in gave back the place of the lookup whose caller left: its account was still named");
    }

    [Fact]
    public async Task WhatTheAllowanceRemembers_NamesTheNetworkAndTheAccount_NeverTheAddress()
    {
        await using var host = await StartAsync();
        foreach (var email in Accounts.Keys)
        {
            await LookUpAsync(host, email);
            await LookUpAsync(host, email);
            await PasswordSignInAsync(host, email);
        }

        var memory = Remembered(host.Services.GetRequiredService<PasskeyLookupAllowance>());

        memory.Should().Contain(entry => entry.Contains("account:" + Accounts["person1@example.com"].ToString("D"), StringComparison.Ordinal),
            "a lookup waits under the account, as its sign-in proof names it");
        memory.Should().Contain(entry => entry.Contains("2001:db8:7:1::/64", StringComparison.Ordinal));
        memory.Should().NotContain(entry => entry.Contains("example.com", StringComparison.OrdinalIgnoreCase),
            "no key holds the address that was asked about");
        foreach (var name in Accounts.Keys.Select(email => email[..email.IndexOf('@')]))
        {
            memory.Should().NotContain(entry => entry.Contains(name, StringComparison.OrdinalIgnoreCase));
        }
    }

    #region Host

    /// <summary>The API's "login" and "passkey-lookup" policies and its rejection handler, as Program.cs registers them.</summary>
    private static void Policies(RateLimiterOptions options)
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
        options.OnRejected = RateLimitRefusal.OnRejected;
    }

    /// <param name="beforeRead">Runs inside the repository's read, with the token the handler hands it.</param>
    /// <param name="afterHandle">Runs once the lookup's handler has ended, answered or not, with the address it was asked.</param>
    private static async Task<FirstPartyHost> StartAsync(
        Func<string, CancellationToken, Task>? beforeRead = null, Action<string>? afterHandle = null)
    {
        var host = await FirstPartyHost.StartAsync(
            [FirstPartyHost.ConsoleApp], cookieEnabled: false, configureRateLimiter: Policies, signInAllowance: new BotDefenseSettings());

        // The real lookup. No address has a passkey here: what is counted is the question, not its answer.
        var passkeys = new Mock<IUserPasskeyRepository>();
        passkeys.Setup(r => r.LookUpForEmailAsync(It.IsAny<string>(), PasskeyTestDoubles.RpId, It.IsAny<CancellationToken>()))
            .Returns(async (string email, string _, CancellationToken cancellationToken) =>
            {
                if (beforeRead is not null)
                {
                    await beforeRead(email, cancellationToken);
                }

                return Accounts.TryGetValue(email.Trim(), out var account)
                    ? new PasskeyAddressLookup(account, HasLivePasskey: false)
                    : PasskeyAddressLookup.Unknown;
            });
        host.Sender.Setup(s => s.Send(It.IsAny<PasskeyLookupQuery>(), It.IsAny<CancellationToken>()))
            .Returns(async (IRequest<ErrorOr<bool>> request, CancellationToken cancellationToken) =>
            {
                var query = (PasskeyLookupQuery)request;
                try
                {
                    return await new PasskeyLookupQueryHandler(PasskeyTestDoubles.Feature(), passkeys.Object, host.PasskeyLookupAllowanceOfTheRequest)
                        .Handle(query, cancellationToken);
                }
                finally
                {
                    afterHandle?.Invoke(query.Email);
                }
            });

        // The three sign-ins, each marking the account it proved, as its real handler does.
        host.Sender.Setup(s => s.Send(It.IsAny<LoginCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<LoginResponse>> request, CancellationToken _) =>
            {
                var command = (LoginCommand)request;
                return Task.FromResult(Accounts.TryGetValue(command.Email, out var account) && command.Password == RightPassword
                    ? SignedIn(host, account)
                    : (ErrorOr<LoginResponse>)UserErrors.InvalidCredentials);
            });
        host.Sender.Setup(s => s.Send(It.IsAny<VerifyPasskeyAssertionCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<LoginResponse>> request, CancellationToken _) =>
                // The passkey names its owner: here, its credential carries the owner's address.
                Task.FromResult(SignedIn(host, Accounts.Single(person =>
                    ((VerifyPasskeyAssertionCommand)request).ResponseJson.Contains(person.Key, StringComparison.Ordinal)).Value)));
        host.Sender.Setup(s => s.Send(It.IsAny<SignInWithEmailCodeCommand>(), It.IsAny<CancellationToken>()))
            .Returns((IRequest<ErrorOr<LoginResponse>> request, CancellationToken _) =>
                // The code was sent to the address the pending sign-in holds: here, its id.
                Task.FromResult(SignedIn(host, Accounts[((SignInWithEmailCodeCommand)request).PendingId])));

        return host;
    }

    private static ErrorOr<LoginResponse> SignedIn(FirstPartyHost host, Guid account)
    {
        host.SignInAllowanceOfTheRequest.SecretAccepted(SignInProof.Account(account));
        return FirstPartyHost.SignIn();
    }

    private static Task<HttpResponseMessage> LookUpAsync(
        FirstPartyHost host, string email, string address = Office, CancellationToken cancellation = default) =>
        PostAsync(host, Lookup, JsonSerializer.Serialize(new { email }), address, cancellation);

    private static Task<HttpResponseMessage> PasswordSignInAsync(
        FirstPartyHost host, string email, string password = RightPassword, string address = Office) =>
        PostAsync(host, Login, JsonSerializer.Serialize(new { email, password }), address);

    private static Task<HttpResponseMessage> PasskeySignInAsync(FirstPartyHost host, string email, string address = Office) =>
        PostAsync(host, PasskeySignIn, JsonSerializer.Serialize(new { credential = new { id = email } }), address);

    private static Task<HttpResponseMessage> EmailCodeSignInAsync(FirstPartyHost host, string email, string address = Office) =>
        PostAsync(host, EmailCodeSignIn, JsonSerializer.Serialize(new { pendingId = email, otp = "123456" }), address);

    private static Task<HttpResponseMessage> PostAsync(
        FirstPartyHost host, string path, string json, string address, CancellationToken cancellation = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("Origin", FirstPartyHost.ConsoleApp);
        request.ForwardedFor(address);
        return host.Client.SendAsync(request, cancellation);
    }

    /// <summary>
    /// The limiter's own refusal: the status, the error contract's transport code, the window's
    /// wait, and nothing issued.
    /// </summary>
    private static async Task ShouldBeTheLimitersRefusalAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        (await FirstPartyHost.ProblemCodeAsync(response)).Should().Be(TransportErrorCodes.RateLimited);
        response.Headers.TryGetValues("Retry-After", out var wait).Should().BeTrue();
        wait!.Single().Should().Be("60", "the window's length, as the window's own refusal says");
        FirstPartyHost.SetCookies(response).Should().BeEmpty("a refused request issues nothing");
    }

    /// <summary>
    /// A refusal as a client sees it: status, headers (but the date), and the problem without its
    /// trace id and its instance, the path each answer names.
    /// </summary>
    private static async Task<(int Status, List<string> Headers, string Body)> AnswerOf(HttpResponseMessage response)
    {
        var headers = response.Headers.Concat(response.Content.Headers)
            .Where(header => !string.Equals(header.Key, "Date", StringComparison.OrdinalIgnoreCase))
            .Select(header => $"{header.Key}: {string.Join(",", header.Value)}")
            .OrderBy(line => line, StringComparer.Ordinal)
            .ToList();
        var problem = System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        problem.Remove("traceId");
        problem.Remove("instance");
        return ((int)response.StatusCode, headers, problem.ToJsonString());
    }

    private static IReadOnlyCollection<string> Warnings(FirstPartyHost host) =>
        host.Warnings.Where(line => line.StartsWith("Rate limit refused", StringComparison.Ordinal)).ToList();

    /// <summary>Every key the allowance keeps, as text: its windows', and its waiting lookups'.</summary>
    private static List<string> Remembered(PasskeyLookupAllowance allowance) =>
        typeof(PasskeyLookupAllowance).GetFields(BindingFlags.NonPublic | BindingFlags.Instance)
            .Select(field => field.GetValue(allowance))
            .OfType<IDictionary>()
            .SelectMany(dictionary => dictionary.Keys.Cast<object>().Select(key => key.ToString()!))
            .ToList();

    #endregion
}
