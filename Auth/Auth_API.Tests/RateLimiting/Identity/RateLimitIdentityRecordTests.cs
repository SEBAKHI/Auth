using System.Security.Cryptography;
using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Infrastructure.Authentication;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Auth_API.Tests.RateLimiting.Identity;

/// <summary>
/// The account bar's per-person record (OI-326 PR D; the owner's word on deviation rows 484 (a) and 485 (a),
/// 2026-12-17), over the real signer, with a clock the tests move.
/// </summary>
/// <remarks>
/// <para>
/// R2-14: the bar signs at most once per person per eighth of the access-token lifetime, and gives the kept
/// identity back, unchanged, while it has half a lifetime left under the current key.
/// </para>
/// <para>
/// R2-13: an identity of the session's person with less than half a lifetime left is renewed ahead on the same
/// record.
/// </para>
/// </remarks>
public sealed class RateLimitIdentityRecordTests : IDisposable
{
    private const int LifetimeMinutes = 15;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(LifetimeMinutes);
    private static readonly TimeSpan Eighth = Lifetime / 8;

    private readonly TestClock _clock = new();
    private readonly SwitchableKeys _keys;
    private readonly JwtTokenService _signer;
    private readonly Mock<IJwtTokenService> _tokens = new();
    private readonly Mock<ILogger<RateLimitIdentityRecord>> _logger = new();
    private readonly RateLimitIdentityRecord _record;
    private int _signatures;

    public RateLimitIdentityRecordTests()
    {
        var first = Settings("k1");
        _keys = new SwitchableKeys(TestSigningKeys.Material(first), TestSigningKeys.Material(Settings("k2")));
        var live = Mock.Of<IOptionsMonitor<JwtSettings>>(monitor => monitor.CurrentValue == first);
        _signer = new JwtTokenService(first, _keys, live, _clock);
        _tokens
            .Setup(t => t.GenerateRateLimitIdentity(It.IsAny<Guid>(), It.IsAny<DateTime>()))
            .Returns((Guid person, DateTime sessionEnds) =>
            {
                _signatures++;
                return _signer.GenerateRateLimitIdentity(person, sessionEnds);
            });
        _record = new RateLimitIdentityRecord(_tokens.Object, _keys, live, _clock, _logger.Object);
    }

    public void Dispose() => _signer.Dispose();

    #region R2-14: one signature per person per eighth, the kept identity given back

    [Fact]
    public void TwoReadsWithoutAnIdentity_InOneEighth_SignOnce_AndBothGetTheSameIdentity()
    {
        var session = Session(Guid.NewGuid());

        var first = _record.ForAccountBar(session, presentedEndsAt: null);
        _clock.Advance(TimeSpan.FromSeconds(30));
        var second = _record.ForAccountBar(session, presentedEndsAt: null);

        first.Should().NotBeNull();
        second.Should().NotBeNull();
        second!.Identity.Should().Be(first!.Identity, "the kept identity, unchanged");
        _signatures.Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASecondSessionOfThePerson_GetsTheKeptIdentity_WithoutASignature_UnderItsOwnCookieAttributes(bool persistent)
    {
        var person = Guid.NewGuid();
        var laptop = _record.ForAccountBar(Session(person), presentedEndsAt: null)!;
        var phone = Session(person, persistent, lasts: TimeSpan.FromDays(7));

        var given = _record.ForAccountBar(phone, presentedEndsAt: null);

        given.Should().NotBeNull();
        given!.Identity.Should().Be(laptop.Identity);
        given.CookieExpiresAt.Should().Be(persistent ? phone.ExpiresAt : null, "the cookie takes the session it is given to");
        _signatures.Should().Be(1);
    }

    [Fact]
    public void AfterTheEighth_NoSignature_WhileTheKeptIdentityHasHalfALifetimeLeft_AndOne_OnceItHasLess()
    {
        var session = Session(Guid.NewGuid());
        var first = _record.ForAccountBar(session, presentedEndsAt: null)!;

        _clock.Advance(Eighth + TimeSpan.FromSeconds(1));
        _record.ForAccountBar(session, presentedEndsAt: null)!.Identity.Should().Be(first.Identity, "more than half its life is left");
        _signatures.Should().Be(1);

        _clock.Advance(Lifetime / 2 - Eighth);
        var next = _record.ForAccountBar(session, presentedEndsAt: null);

        next.Should().NotBeNull();
        next!.Identity.Should().NotBe(first.Identity, "less than half its life is left");
        EndOf(next.Identity).Should().Be(Seconds(_clock.UtcNow + Lifetime));
        _signatures.Should().Be(2);
    }

    [Fact]
    public void AKeptIdentityUnderAKeyNoLongerCurrent_IsNotGivenBack_AndOneSignatureFollows()
    {
        var session = Session(Guid.NewGuid());
        var first = _record.ForAccountBar(session, presentedEndsAt: null)!;
        _keys.SecondSigns = true;

        _record.ForAccountBar(session, presentedEndsAt: null).Should().BeNull(
            "its key no longer signs, and the person's eighth has not passed: the read is a visitor's");
        _clock.Advance(Eighth);
        var next = _record.ForAccountBar(session, presentedEndsAt: null);

        KidOf(first.Identity).Should().Be("k1");
        next.Should().NotBeNull();
        KidOf(next!.Identity).Should().Be("k2");
        _signatures.Should().Be(2);
    }

    [Fact]
    public void AKeptIdentityWithLessThanHalfALifetimeLeft_IsNotGivenBack_AndTheReadIsAVisitorsUntilTheEighthPasses()
    {
        var person = Guid.NewGuid();
        // A session near its end signs an identity that ends with it, short of half a lifetime.
        var ending = Session(person, lasts: TimeSpan.FromMinutes(5));
        var short_ = _record.ForAccountBar(ending, presentedEndsAt: null)!;
        var other = Session(person);

        var inside = _record.ForAccountBar(other, presentedEndsAt: null);
        _clock.Advance(Eighth);
        var after = _record.ForAccountBar(other, presentedEndsAt: null);

        EndOf(short_.Identity).Should().Be(Seconds(ending.ExpiresAt));
        inside.Should().BeNull("too little is left to give it back, and the eighth has not passed");
        after.Should().NotBeNull();
        EndOf(after!.Identity).Should().Be(Seconds(_clock.UtcNow + Lifetime));
        _signatures.Should().Be(2);
    }

    /// <summary>Review of #231 (R2-6): a signing failure gives no identity, and is not tried again inside the eighth.</summary>
    [Fact]
    public void ASigningFailure_GivesNoIdentity_AndIsNotRetriedInsideTheEighth()
    {
        _tokens
            .Setup(t => t.GenerateRateLimitIdentity(It.IsAny<Guid>(), It.IsAny<DateTime>()))
            .Throws(new CryptographicException("the key is unavailable"));
        var session = Session(Guid.NewGuid());

        _record.ForAccountBar(session, presentedEndsAt: null).Should().BeNull();
        _record.ForAccountBar(session, presentedEndsAt: null).Should().BeNull();

        _tokens.Verify(t => t.GenerateRateLimitIdentity(It.IsAny<Guid>(), It.IsAny<DateTime>()), Times.Once(),
            "the eighth starts with the attempt");
        _logger.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.Is<CryptographicException>(exception => exception != null),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once());
    }

    #endregion

    #region R2-13: renewal ahead, on the same record

    [Fact]
    public void AnIdentityOfThePersonWithHalfALifetimeLeft_NeedsNothing()
    {
        _record.ForAccountBar(Session(Guid.NewGuid()), presentedEndsAt: _clock.UtcNow + Lifetime / 2).Should().BeNull();
        _signatures.Should().Be(0);
    }

    [Fact]
    public void TheSameNearExpiryIdentity_PresentedAgain_IsRenewedOnce_AndThenGetsTheRenewedOneBack()
    {
        var session = Session(Guid.NewGuid());
        var nearExpiry = _clock.UtcNow + TimeSpan.FromMinutes(5);

        var renewed = _record.ForAccountBar(session, nearExpiry);
        var again = _record.ForAccountBar(session, nearExpiry);
        _clock.Advance(Eighth * 2);
        var later = _record.ForAccountBar(session, nearExpiry);

        renewed.Should().NotBeNull();
        EndOf(renewed!.Identity).Should().Be(Seconds(nearExpiry - TimeSpan.FromMinutes(5) + Lifetime), "a fresh lifetime");
        again!.Identity.Should().Be(renewed.Identity);
        later!.Identity.Should().Be(renewed.Identity, "a replay of the old identity gets the renewed one back, unsigned");
        _signatures.Should().Be(1);
    }

    [Fact]
    public void TwoPersons_EachRenewAhead()
    {
        var nearExpiry = _clock.UtcNow + TimeSpan.FromMinutes(5);

        _record.ForAccountBar(Session(Guid.NewGuid()), nearExpiry).Should().NotBeNull();
        _record.ForAccountBar(Session(Guid.NewGuid()), nearExpiry).Should().NotBeNull();

        _signatures.Should().Be(2, "each person has a slot of their own");
    }

    [Fact]
    public void APersonReadingTheBarEveryMinuteForAnHour_NeverLandsInTheVisitorsPartition()
    {
        var session = Session(Guid.NewGuid());
        string? browser = null;

        for (var minute = 0; minute <= 60; minute++)
        {
            // What both hosts verify at this minute: the browser's identity while it has not ended (no skew).
            DateTime? presented = browser is not null && EndOf(browser) > _clock.UtcNow ? EndOf(browser) : null;
            if (minute > 0)
            {
                presented.Should().NotBeNull("at minute {0} the read carries a live identity: it counts on the person", minute);
            }

            if (_record.ForAccountBar(session, presented) is { } given)
            {
                browser = given.Identity;
            }

            _clock.Advance(TimeSpan.FromMinutes(1));
        }

        _signatures.Should().Be(8, "the first read, then a renewal each time less than half a lifetime is left: minutes 8, 16, ... 56");
    }

    #endregion

    private IdpSession Session(Guid person, bool persistent = false, TimeSpan? lasts = null) =>
        IdpSession.Create(Guid.NewGuid(), person, "hash", persistent, lasts ?? TimeSpan.FromHours(10), _clock.UtcNow, null, null);

    private static JwtSettings Settings(string kid) => new()
    {
        Issuer = "https://auth.example.com",
        Audience = "authsystem-api",
        KeyId = kid,
        PrivateKeyPem = TestSigningKeys.NewPrivateKeyPem(),
        AccessTokenLifetimeMinutes = LifetimeMinutes,
    };

    private static DateTime EndOf(string identity) => new JsonWebToken(identity).ValidTo;

    private static string KidOf(string identity) => new JsonWebToken(identity).Kid;

    /// <summary>A time as a JWT's exp holds it: whole seconds.</summary>
    private static DateTime Seconds(DateTime time) => DateTime.UnixEpoch.AddSeconds(Math.Floor((time - DateTime.UnixEpoch).TotalSeconds));

    /// <summary>A clock whose wall and monotonic counts move together, by the test's hand.</summary>
    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        private long _timestamp = 1_000_000;

        public DateTime UtcNow => _now.UtcDateTime;

        public override DateTimeOffset GetUtcNow() => _now;

        public override long GetTimestamp() => _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void Advance(TimeSpan by)
        {
            _now += by;
            _timestamp += by.Ticks;
        }
    }

    /// <summary>A ring of two keys whose current one the test switches, as a rotation or a removal does.</summary>
    private sealed class SwitchableKeys(ISigningKeyMaterial first, ISigningKeyMaterial second) : ISigningKeyMaterial
    {
        public bool SecondSigns { get; set; }

        public SigningCredentials Current => (SecondSigns ? second : first).Current;

        public IReadOnlyList<SecurityKey> VerificationKeys(DateTimeOffset now) =>
            [.. first.VerificationKeys(now), .. second.VerificationKeys(now)];

        public IReadOnlyList<RsaSecurityKey> PublishedKeys(DateTimeOffset now) =>
            [.. first.PublishedKeys(now), .. second.PublishedKeys(now)];
    }
}
