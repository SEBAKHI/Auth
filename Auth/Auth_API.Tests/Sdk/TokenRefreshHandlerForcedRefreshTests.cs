using System.Net;
using System.Text;
using Auth_API.Common.FirstParty;
using Auth.Sdk;
using Auth.Sdk.TokenManagement;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Auth_API.Tests.Sdk;

/// <summary>
/// SDK 2.1 (S12, TS8): a stored token the AuthSystem refuses before it expires (its signing key was
/// withdrawn, its session ended) is refreshed once and the request retried with the new token.
/// Until 2.1 the handler refreshed only a token near its expiry, so it retried with the refused
/// token itself and the application stayed refused until that token expired.
/// Since 2.3.3 (S14) what the token store holds decides, before a request as after a refusal.
/// </summary>
/// <remarks>
/// The protected API and the refresh endpoint are scripted transports. A token is an hour from
/// expiry, far outside <see cref="AuthSystemOptions.RefreshBufferSeconds"/>, unless a test stores one
/// inside it. One class for both, because the refresh's lock is the process's.
/// </remarks>
public sealed class TokenRefreshHandlerForcedRefreshTests : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private readonly ScriptedApi _api = new();
    private readonly ScriptedRefresh _refresh = new();
    private readonly StoreThatCanFail _store = new();
    private readonly HttpClient _client;

    public TokenRefreshHandlerForcedRefreshTests()
    {
        _store.SetAsync("access-0", "refresh-0", 3600).GetAwaiter().GetResult();
        _client = ClientWith(autoRefresh: true);
    }

    public void Dispose()
    {
        // A test that fails while an answer is held must not keep the process's lock from the next one.
        _refresh.LetGo();
        _client.Dispose();
    }

    private HttpClient ClientWith(bool autoRefresh)
    {
        var handler = new TokenRefreshHandler(
            _store,
            Options.Create(new AuthSystemOptions
            {
                BaseUrl = "https://auth.example.com",
                RefreshBufferSeconds = 120,
                EnableAutoRefresh = autoRefresh,
            }),
            NullLogger<TokenRefreshHandler>.Instance,
            new ForcedRefreshGuard(),
            () => new HttpClient(_refresh, disposeHandler: false) { BaseAddress = new Uri("https://auth.example.com") })
        {
            InnerHandler = _api
        };
        return new HttpClient(handler) { BaseAddress = new Uri("https://app.example.com") };
    }

    /// <summary>Stores the first pair again, its access token this many seconds from its expiry.</summary>
    private Task StoreExpiringIn(int seconds) => _store.SetAsync("access-0", "refresh-0", seconds);

    /// <summary>The pair the store holds, or null when it is empty.</summary>
    private async Task<(string Access, string Refresh)?> StoredPair() =>
        await _store.GetAsync() is { } stored ? (stored.AccessToken, stored.RefreshToken) : null;

    [Fact]
    public async Task ARefusedTokenThatHasNotExpired_IsRefreshedOnce_AndTheRequestRetriedWithTheNewOne()
    {
        _api.Refuse("access-0");

        var response = await _client.GetAsync("/orders");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _refresh.Calls.Should().Be(1);
        _refresh.Presented.Should().Equal("refresh-0");
        _api.Seen.Should().Equal("access-0", "access-1");
        (await _store.GetAsync())!.AccessToken.Should().Be("access-1");
    }

    [Fact]
    public async Task ConcurrentRequestsRefusedOnTheSameToken_ShareOneRefresh()
    {
        _api.Refuse("access-0");
        _api.HoldUntil(requests: 2);

        var responses = await Task.WhenAll(_client.GetAsync("/orders"), _client.GetAsync("/invoices"));

        responses.Should().OnlyContain(response => response.StatusCode == HttpStatusCode.OK);
        _refresh.Calls.Should().Be(1, "the second request finds the token already replaced and uses the replacement");
        _api.Seen.Count(token => token == "access-1").Should().Be(2);
    }

    [Fact]
    public async Task ATokenAForcedRefreshProduced_IsNotForcedAgain_UntilARequestWithItSucceeds()
    {
        _api.Refuse("access-0", "access-1");

        (await _client.GetAsync("/orders")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.GetAsync("/orders")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _refresh.Calls.Should().Be(1, "the replacement was refused too: refreshing again would cost a refresh per request");

        // A request with it succeeds: from then on a refusal of it is worth one refresh again.
        _api.Refuse();
        (await _client.GetAsync("/orders")).StatusCode.Should().Be(HttpStatusCode.OK);
        _api.Refuse("access-1");
        (await _client.GetAsync("/orders")).StatusCode.Should().Be(HttpStatusCode.OK);

        _refresh.Calls.Should().Be(2);
        (await _store.GetAsync())!.AccessToken.Should().Be("access-2");
    }

    [Fact]
    public async Task ARefreshTheAuthSystemRefuses_LeavesTheRefusalAsItIs()
    {
        _api.Refuse("access-0");
        _refresh.RefuseNext = true;

        var response = await _client.GetAsync("/orders");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _api.Seen.Should().Equal("access-0");
        (await _store.GetAsync()).Should().BeNull("a refused refresh token ends the stored session, as before");
    }

    [Fact]
    public async Task ARefusedTokenWhoseRefreshFailed_IsNotRefreshedAgainOnTheNextRefusal()
    {
        _api.Refuse("access-0");
        _refresh.FailWith = HttpStatusCode.ServiceUnavailable;

        (await _client.GetAsync("/orders")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.GetAsync("/orders")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.GetAsync("/orders")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        _refresh.Calls.Should().Be(1, "one forced refresh per refused value: a busy AuthSystem is not asked again per request");
        (await _store.GetAsync())!.AccessToken.Should().Be("access-0", "the session is kept for the refresh at expiry");
    }

    #region S14: what the store holds decides

    [Fact]
    public async Task ATokenNearItsExpiry_IsRefreshedFirst_AndTheRequestCarriesTheNewOne()
    {
        await StoreExpiringIn(60);

        await _client.GetAsync("/orders");

        _refresh.Presented.Should().Equal("refresh-0");
        _api.Seen.Should().Equal("access-1");
        (await StoredPair()).Should().Be(("access-1", "refresh-1"));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, null)]
    [InlineData(HttpStatusCode.TooManyRequests, null)]
    [InlineData(HttpStatusCode.Forbidden, null)]
    [InlineData(HttpStatusCode.Forbidden, "Application.Inactive")]
    [InlineData(HttpStatusCode.Unauthorized, null)]
    public async Task AFailedEarlyRefresh_LeavesTheRequestTheTokenThatIsStillGood(HttpStatusCode status, string? code)
    {
        await StoreExpiringIn(60);
        _refresh.FailWith = status;
        _refresh.FailWithCode = code;

        await _client.GetAsync("/orders");

        _api.Seen.Should().Equal("access-0");
        _refresh.Calls.Should().Be(1);
        (await StoredPair()).Should().Be(("access-0", "refresh-0"), "no such answer says that the session has ended");
    }

    [Fact]
    public async Task AnExpiredTokenWhoseRefreshFails_IsNotSent_AndThePairStays()
    {
        await StoreExpiringIn(-1);
        _refresh.FailWith = HttpStatusCode.ServiceUnavailable;

        await _client.GetAsync("/orders");

        _api.Seen.Should().Equal("");
        (await StoredPair()).Should().Be(("access-0", "refresh-0"), "the next request asks for its refresh again");
    }

    [Fact]
    public async Task AnEarlyRefreshOfASessionThatHasEnded_EmptiesTheStore_AndTheRequestCarriesNoToken()
    {
        await StoreExpiringIn(60);
        _refresh.RefuseNext = true;

        await _client.GetAsync("/orders");

        _api.Seen.Should().Equal("");
        (await StoredPair()).Should().BeNull();
    }

    /// <summary>New access tokens as short as the buffer: the second request refreshes too, and spends what the first stored.</summary>
    [Fact]
    public async Task TwoRequestsAtOnce_NeverSpendOneRefreshTokenTwice()
    {
        await StoreExpiringIn(-1);
        _refresh.ExpiresIn = 60;
        _refresh.Hold();

        var both = Task.WhenAll(_client.GetAsync("/orders"), _client.GetAsync("/invoices"));
        await _refresh.Asked.WaitAsync(Limit);
        _refresh.LetGo();
        await both.WaitAsync(Limit);

        _refresh.Presented.Should().Equal("refresh-0", "refresh-1");
    }

    [Fact]
    public async Task AStoreEmptiedWhileARefreshIsUnderWay_StaysEmpty_AndNoRequestCarriesAToken()
    {
        await StoreExpiringIn(-1);
        _refresh.Hold();

        var both = Task.WhenAll(_client.GetAsync("/orders"), _client.GetAsync("/invoices"));
        await _refresh.Asked.WaitAsync(Limit);
        await _store.ClearAsync();
        _refresh.LetGo();
        await both.WaitAsync(Limit);

        _refresh.Calls.Should().Be(1, "the request that waited finds nothing to refresh");
        _api.Seen.Should().Equal("", "");
        (await StoredPair()).Should().BeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASignInWhileARefreshIsUnderWay_Stands_WhateverTheRefreshBrings(bool refused)
    {
        await StoreExpiringIn(60);
        _refresh.RefuseNext = refused;
        _refresh.Hold();

        var request = _client.GetAsync("/orders");
        await _refresh.Asked.WaitAsync(Limit);
        await _store.SetAsync("access-of-the-new-sign-in", "refresh-of-the-new-sign-in", 3600);
        _refresh.LetGo();
        await request.WaitAsync(Limit);

        _api.Seen.Should().Equal("access-of-the-new-sign-in");
        (await StoredPair()).Should().Be(("access-of-the-new-sign-in", "refresh-of-the-new-sign-in"));
    }

    [Fact]
    public async Task ASignInDuringARefusedTokensRefresh_IsRefreshedLikeAnyOther_WhenItsOwnTokenIsRefused()
    {
        _api.Refuse("access-0");
        _refresh.Hold();

        var request = _client.GetAsync("/orders");
        await _refresh.Asked.WaitAsync(Limit);
        await _store.SetAsync("access-of-the-new-sign-in", "refresh-of-the-new-sign-in", 3600);
        _api.Refuse("access-of-the-new-sign-in");
        _refresh.LetGo();
        await request.WaitAsync(Limit);
        var response = await _client.GetAsync("/orders").WaitAsync(Limit);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _refresh.Presented.Should().Equal("refresh-0", "refresh-of-the-new-sign-in");
    }

    /// <summary>The next request starts while the refresh is still under way, so it also shows who holds the lock then.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACallerWhoLeavesDuringARefresh_EndsAtOnce_AndTheNextRequestGetsWhatItBrought(bool afterARefusal)
    {
        if (afterARefusal)
        {
            _api.Refuse("access-0");
        }
        else
        {
            await StoreExpiringIn(-1);
        }

        _refresh.Hold();
        using var caller = new CancellationTokenSource();
        var left = _client.GetAsync("/orders", caller.Token);
        await _refresh.Asked.WaitAsync(Limit);
        await caller.CancelAsync();
        await left.Invoking(call => call.WaitAsync(TimeSpan.FromSeconds(2))).Should().ThrowAsync<OperationCanceledException>("the answer is still held");

        var next = _client.GetAsync("/orders");
        _refresh.LetGo();
        var response = await next.WaitAsync(Limit);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _api.Seen[^1].Should().Be("access-1");
        _refresh.Presented.Should().Equal(["refresh-0"], "the AuthSystem takes a refresh token that is presented twice for a stolen one");
        (await StoredPair()).Should().Be(("access-1", "refresh-1"));
    }

    [Fact]
    public async Task ARefreshUnderWay_HoldsUpNoRequestWhoseTokenIsStillGood()
    {
        await StoreExpiringIn(60);
        _refresh.Hold();
        var first = _client.GetAsync("/orders");
        await _refresh.Asked.WaitAsync(Limit);

        await _client.GetAsync("/invoices").WaitAsync(TimeSpan.FromSeconds(2));
        _refresh.LetGo();
        await first.WaitAsync(Limit);

        _api.Seen.Should().Equal("access-0", "access-1");
        _refresh.Calls.Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAccessTokenStoredWithoutARefreshToken_IsUsedForAsLongAsItIsGood(bool refused)
    {
        await _store.SetAsync("access-0", "", 60);
        _api.Refuse(refused ? ["access-0"] : []);

        await _client.GetAsync("/orders");

        _api.Seen.Should().Equal("access-0");
        _refresh.Calls.Should().Be(0, "there is nothing to refresh it with");
        (await StoredPair()).Should().Be(("access-0", ""));
    }

    [Fact]
    public async Task AStoreThatCannotBeReadOnceTheAnswerIsThere_StillGetsTheNewPair()
    {
        await StoreExpiringIn(60);
        _refresh.Hold();
        var request = _client.GetAsync("/orders");
        await _refresh.Asked.WaitAsync(Limit);

        _store.FailNextRead = true;
        _refresh.LetGo();
        await request.WaitAsync(Limit);

        (await StoredPair()).Should().Be(("access-1", "refresh-1"), "the refresh token it replaces is spent");
        _api.Seen.Should().Equal("access-1");
    }

    [Fact]
    public async Task WithTheSwitchOff_ARequestGoesOutAsTheApplicationWroteIt()
    {
        await StoreExpiringIn(60);
        using var client = ClientWith(autoRefresh: false);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/orders");
        request.Headers.Authorization = new("Bearer", "the-applications-own");

        await client.SendAsync(request);

        _api.Seen.Should().Equal("the-applications-own");
        _refresh.Calls.Should().Be(0);
    }

    [Fact]
    public void TheRefusalsThatEndASession_AreTheAuthSystemsOwn() =>
        TokenRefreshHandler.FinalRefreshRejections.Should().BeEquivalentTo(FirstPartySessionResultFilter.FinalRefreshRejections);

    #endregion

    /// <summary>The protected API: refuses the listed tokens, answers 200 to any other.</summary>
    private sealed class ScriptedApi : HttpMessageHandler
    {
        private readonly object _gate = new();
        private HashSet<string> _refused = [];
        private TaskCompletionSource? _hold;
        private int _holdCount;

        public List<string> Seen { get; } = [];

        public void Refuse(params string[] tokens)
        {
            lock (_gate)
            {
                _refused = [.. tokens];
            }
        }

        /// <summary>Holds the first answers until <paramref name="requests"/> have arrived, so they overlap.</summary>
        public void HoldUntil(int requests)
        {
            _hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _holdCount = requests;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var token = request.Headers.Authorization?.Parameter ?? "";
            bool refused;
            TaskCompletionSource? hold;
            lock (_gate)
            {
                Seen.Add(token);
                refused = _refused.Contains(token);
                hold = _hold;
                if (hold is not null && Seen.Count >= _holdCount)
                {
                    _hold = null;
                    hold.SetResult();
                }
            }

            if (hold is not null)
            {
                await hold.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }

            return new HttpResponseMessage(refused ? HttpStatusCode.Unauthorized : HttpStatusCode.OK);
        }
    }

    /// <summary>The library's own store, one of whose reads can be made to fail, as one over a network does.</summary>
    private sealed class StoreThatCanFail : ITokenStore
    {
        private readonly InMemoryTokenStore _kept = new();

        public bool FailNextRead { get; set; }

        public Task<TokenSet?> GetAsync(CancellationToken cancellationToken = default)
        {
            if (FailNextRead)
            {
                FailNextRead = false;
                throw new TimeoutException("the store did not answer");
            }

            return _kept.GetAsync(cancellationToken);
        }

        public Task SetAsync(string accessToken, string refreshToken, int expiresInSeconds, CancellationToken cancellationToken = default) =>
            _kept.SetAsync(accessToken, refreshToken, expiresInSeconds, cancellationToken);

        public Task ClearAsync(CancellationToken cancellationToken = default) => _kept.ClearAsync(cancellationToken);
    }

    /// <summary>
    /// The refresh endpoint: rotates <c>refresh-n</c> into <c>access-(n+1)</c>, <c>refresh-(n+1)</c>, and
    /// takes a token that is presented again for a stolen one, as the AuthSystem does.
    /// </summary>
    private sealed class ScriptedRefresh : HttpMessageHandler
    {
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _letGo = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _held;
        private int _issued;

        public int Calls => Presented.Count;

        public List<string> Presented { get; } = [];

        /// <summary>When set, the session has ended: the refresh token is refused as the AuthSystem refuses it, by its code.</summary>
        public bool RefuseNext { get; set; }

        /// <summary>When set, every refresh fails with this status and stores nothing.</summary>
        public HttpStatusCode? FailWith { get; set; }

        /// <summary>The code in the body of <see cref="FailWith"/>, or null for an answer without a body.</summary>
        public string? FailWithCode { get; set; }

        /// <summary>The lifetime, in seconds, of the access tokens it issues.</summary>
        public int ExpiresIn { get; set; } = 3600;

        /// <summary>Completes when the first refresh has arrived.</summary>
        public Task Asked => _asked.Task;

        /// <summary>Keeps every answer back until <see cref="LetGo"/>.</summary>
        public void Hold() => _held = true;

        public void LetGo() => _letGo.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.RequestUri!.AbsolutePath.Should().Be("/api/v1/auth/refresh");
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var presented = System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("refreshToken").GetString()!;
            bool presentedBefore;
            lock (Presented)
            {
                presentedBefore = Presented.Contains(presented);
                Presented.Add(presented);
            }

            _asked.TrySetResult();
            if (presentedBefore)
            {
                return Refusal(HttpStatusCode.Forbidden, "Auth.TokenRevoked");
            }

            if (_held)
            {
                await _letGo.Task.WaitAsync(Limit, cancellationToken);
            }

            if (RefuseNext)
            {
                return Refusal(HttpStatusCode.Forbidden, "Auth.RefreshTokenRevoked");
            }

            if (FailWith is { } status)
            {
                return FailWithCode is { } code ? Refusal(status, code) : new HttpResponseMessage(status);
            }

            var n = Interlocked.Increment(ref _issued);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $$"""{"accessToken":"access-{{n}}","refreshToken":"refresh-{{n}}","expiresIn":{{ExpiresIn}}}""",
                    Encoding.UTF8,
                    "application/json")
            };
        }

        private static HttpResponseMessage Refusal(HttpStatusCode status, string code) => new(status)
        {
            Content = new StringContent($$"""{"status":{{(int)status}},"code":"{{code}}"}""", Encoding.UTF8, "application/problem+json")
        };
    }
}
