using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// OI-326 PR E, the source of a sign-in attempt: <c>LoginAttempts.SourceKey</c> is the network the rate
/// limits count its address on (an IPv4 address or an IPv6 /64) and <c>SourceWideKey</c> that network's /48.
/// The per-source ceiling counts both (T-E1), a row written before them by its address in every form it may
/// hold (T-E2), the familiar source reads the /64 alone (T-E3), and the insert and the two-factor settlement
/// write both with the address (T-E4). A recording connection stands in for the database, so these hold what
/// the repository sends; the statements were run as written against a throwaway LocalDB database (see the PR).
/// </summary>
public sealed class LoginAttemptSourceTests
{
    private static readonly Guid Account = Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff");

    private const int MaxFailedAttempts = 5;

    #region T-E1: the ceiling, per network and per /48

    [Theory]
    [InlineData("2001:db8:1:2::10", "2001:db8:1:2:ffff:ffff:ffff:fffe")]
    [InlineData("203.0.113.7", "::ffff:203.0.113.7")]
    public async Task TwoAddressesOfOneNetwork_CountOnOneSource(string one, string other)
    {
        var first = await CeilingCommandAsync(one, network: 0, wide: 0);
        var second = await CeilingCommandAsync(other, network: 0, wide: 0);

        first.Parameters["SourceKey"].Should().NotBeNull()
            .And.Be(second.Parameters["SourceKey"], "{0} and {1} are one network: changing between them brings no fresh allowance", one, other);
        first.Parameters["SourceWideKey"].Should().Be(second.Parameters["SourceWideKey"]);
    }

    [Fact]
    public void TwoSlash64sOfOneSlash48_EachAreASource_OfOneSlash48()
    {
        var one = LoginAttemptSource.Of("2001:db8:1:2::1");
        var other = LoginAttemptSource.Of("2001:db8:1:3::1");

        one.Key.Should().Be("2001:db8:1:2::/64");
        other.Key.Should().Be("2001:db8:1:3::/64", "another /64 has a ceiling of its own");
        one.WideKey.Should().Be("2001:db8:1::/48").And.Be(other.WideKey, "and both count on the one /48");
    }

    [Fact]
    public void AnIpv4AddressWrittenInIpv6Form_IsThatIpv4Address_WithNoSlash48()
    {
        var mapped = LoginAttemptSource.Of("::ffff:203.0.113.7");

        mapped.Key.Should().Be("203.0.113.7").And.Be(LoginAttemptSource.Of("203.0.113.7").Key);
        mapped.WideKey.Should().BeNull("an IPv4 address has no /48 layer");
    }

    /// <summary>
    /// The network's count to the ceiling, its /48's to fifty times it (Q5), IPv4 without a /48. Deliberate
    /// breaks: drop the /48 layer (the row of 250 is red); count the network by the address (the statement
    /// check is red).
    /// </summary>
    [Theory]
    [InlineData("2001:db8:1:2::1", 5, 5, true)]
    [InlineData("2001:db8:1:2::1", 4, 249, false)]
    [InlineData("2001:db8:1:2::1", 4, 250, true)]
    [InlineData("2001:db8:1:2::1", 0, 250, true)]
    [InlineData("203.0.113.7", 4, 1_000, false)]
    [InlineData("203.0.113.7", 5, 0, true)]
    public async Task TheCeiling_IsTheNetworksCount_OrItsSlash48sAtFiftyTimes(string address, int network, int wide, bool reached)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0, rowFor: _ => new { Network = network, WideNetwork = wide });

        var result = await new LoginAttemptRepository(db).HasReachedSourceFailureCeilingAsync(
            Account, address, MaxFailedAttempts, TimeSpan.FromMinutes(15), CancellationToken.None);

        result.Should().Be(reached);
        var command = db.Commands.Should().ContainSingle().Subject;
        var sql = LockSql.Normalize(command.CommandText);
        sql.Should().Contain("COUNT(CASE WHEN SourceKey = @SourceKey OR (SourceKey IS NULL AND")
            .And.Contain("COUNT(CASE WHEN SourceWideKey = @SourceWideKey OR (SourceKey IS NULL AND")
            .And.Contain("WHERE UserId = @UserId AND IsSuccessful = 0 AND FailureReason = @WrongPassword AND AttemptedAt >= @Since");
        command.Parameters["UserId"].Should().Be(Account);
        command.Parameters["WrongPassword"].Should().Be(LoginFailureReasons.InvalidPassword, "only genuine wrong passwords count");
        command.Parameters["SourceKey"].Should().Be(LoginAttemptSource.Of(address).Key);
        command.Parameters["SourceWideKey"].Should().Be(LoginAttemptSource.Of(address).WideKey);
    }

    #endregion

    #region T-E2: the transitional read

    /// <summary>
    /// A row written before the keys is counted by its address, in the forms such a row holds: the canonical
    /// text, an IPv4 address in its IPv6 form, and either with a port. Deliberate break: drop the transitional
    /// read from the network's count; red.
    /// </summary>
    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7", "::ffff:203.0.113.7", "203.0.113.7:", "[::ffff:203.0.113.7]:")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7", "::ffff:203.0.113.7", "203.0.113.7:", "[::ffff:203.0.113.7]:")]
    [InlineData("2001:db8::7", "2001:db8::7", null, "[2001:db8::7]:", null)]
    public async Task ARowWrittenBeforeTheKeys_CountsByItsAddress_InEveryFormItMayHold(
        string address, string canonical, string? mapped, string portPrefix, string? mappedPortPrefix)
    {
        var command = await CeilingCommandAsync(address, network: 0, wide: 0);

        command.Parameters["Address"].Should().Be(canonical);
        command.Parameters["MappedAddress"].Should().Be(mapped);
        command.Parameters["PortPrefix"].Should().Be(portPrefix);
        command.Parameters["MappedPortPrefix"].Should().Be(mappedPortPrefix);

        var sql = LockSql.Normalize(command.CommandText);
        var legacy = LockSql.Normalize(LoginAttemptSource.LegacyMatch);
        sql.Should().Contain($"SourceKey = @SourceKey OR {legacy}", "the network counts an older row by its address")
            .And.Contain($"SourceWideKey = @SourceWideKey OR {legacy}", "and so does its /48: one address is in both");
    }

    [Fact]
    public void TheTransitionalRead_TakesTheCanonicalText_TheMappedForm_AndAPortOfOneToFiveDigits()
    {
        // Whitespace collapsed only: the port's class is in brackets.
        var legacy = System.Text.RegularExpressions.Regex.Replace(LoginAttemptSource.LegacyMatch, @"\s+", " ");

        legacy.Should().StartWith("([SourceKey] IS NULL AND", "only a row without its keys");
        legacy.Should().Contain("[IpAddress] IN (@Address, @MappedAddress)");
        foreach (var prefix in new[] { "@PortPrefix", "@MappedPortPrefix" })
        {
            legacy.Should().Contain($"LEFT([IpAddress], LEN({prefix})) = {prefix}")
                .And.Contain($"LEN([IpAddress]) BETWEEN LEN({prefix}) + 1 AND LEN({prefix}) + 5")
                .And.Contain($"SUBSTRING([IpAddress], LEN({prefix}) + 1, 5) NOT LIKE N'%[^0-9]%'");
        }
    }

    [Fact]
    public async Task ATextThatIsNoAddress_CountsAsTheLimitsCountIt_AndAnOlderRowByThatText()
    {
        var command = await CeilingCommandAsync("not-an-address", network: 0, wide: 0);

        command.Parameters["SourceKey"].Should().Be("unknown", "RateLimitAddress counts it on its one shared bucket");
        command.Parameters["SourceWideKey"].Should().BeNull();
        command.Parameters["Address"].Should().Be("not-an-address", "an older row is matched by its text, as before");
        command.Parameters["MappedAddress"].Should().BeNull();
        command.Parameters["PortPrefix"].Should().BeNull();
    }

    #endregion

    #region T-E3: the familiar source

    /// <summary>
    /// A success from another address of the same /64 is familiar; one from another /64 of the same /48 is
    /// not: the familiar check reads the /64 alone. Deliberate break: read the /48 there; red.
    /// </summary>
    [Fact]
    public async Task TheFamiliarSource_IsTheSlash64_NeverTheSlash48()
    {
        var sameNetwork = await FamiliarCommandAsync("2001:db8:1:2::abcd");
        var otherNetwork = await FamiliarCommandAsync("2001:db8:1:3::1");

        sameNetwork.Parameters["SourceKey"].Should().Be(LoginAttemptSource.Of("2001:db8:1:2::1").Key,
            "a success from 2001:db8:1:2::1 makes the rest of its /64 familiar");
        otherNetwork.Parameters["SourceKey"].Should().NotBe(sameNetwork.Parameters["SourceKey"],
            "another /64 of the same /48 is another source");

        var sql = LockSql.Normalize(LoginAttemptRepository.FamiliarSourceSql);
        sql.Should().Contain("AND @SourceKey IS NOT NULL AND (SourceKey = @SourceKey OR (SourceKey IS NULL AND");
        sql.Should().NotContain("SourceWideKey", "a /48 is a whole site, never the owner's own network");
        sql.Should().Contain("AND @DeviceId IS NOT NULL AND DeviceId = @DeviceId", "the device check is unchanged");
    }

    #endregion

    #region T-E4: the keys are written with the address

    /// <summary>
    /// The settlement of a two-factor sign-in writes the two keys with the settling request's address, and
    /// keeps both where it keeps the address. Deliberate break: leave the keys out of the settlement; red.
    /// </summary>
    [Theory]
    [InlineData("2001:db8:1:2::9", "2001:db8:1:2::/64", "2001:db8:1::/48")]
    [InlineData("203.0.113.9", "203.0.113.9", null)]
    public async Task TheSettlement_WritesBothKeys_WithTheAddress(string address, string key, string? wideKey)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1, scalarFor: _ => Guid.NewGuid());

        await new LoginAttemptRepository(db).ResolveTwoFactorCeremonyAsync(
            Guid.NewGuid(), true, null, address, "Firefox/121.0", CancellationToken.None);

        var command = db.Commands.Should().ContainSingle().Subject;
        var sql = LockSql.Normalize(command.CommandText);
        sql.Should().Contain("SourceKey = CASE WHEN @Succeeded = 1 AND @IpAddress IS NOT NULL THEN @SourceKey ELSE SourceKey END")
            .And.Contain("SourceWideKey = CASE WHEN @Succeeded = 1 AND @IpAddress IS NOT NULL THEN @SourceWideKey ELSE SourceWideKey END",
                "the /48 follows the address too: an IPv4 address replaces an IPv6 one's /48 with none");
        command.Parameters["SourceKey"].Should().Be(key);
        command.Parameters["SourceWideKey"].Should().Be(wideKey);
    }

    [Fact]
    public async Task TheInsert_WritesBothKeys_FromTheWholeAddress()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var attempt = LoginAttempt.CreateFailure(
            "user@example.com", LoginFailureReasons.InvalidPassword, "2001:db8:1:2::9", "Firefox/121.0", userId: Account);

        await new LoginAttemptRepository(db).CreateAsync(attempt, CancellationToken.None);

        var command = db.Commands.Should().ContainSingle().Subject;
        LockSql.Normalize(command.CommandText).Should().Contain("@TwoFactorChallengeId, @SourceKey, @SourceWideKey )");
        command.Parameters["SourceKey"].Should().Be("2001:db8:1:2::/64");
        command.Parameters["SourceWideKey"].Should().Be("2001:db8:1::/48");
    }

    #endregion

    private static async Task<RecordedCommand> CeilingCommandAsync(string address, int network, int wide)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0, rowFor: _ => new { Network = network, WideNetwork = wide });
        await new LoginAttemptRepository(db).HasReachedSourceFailureCeilingAsync(
            Account, address, MaxFailedAttempts, TimeSpan.FromMinutes(15), CancellationToken.None);
        return db.Commands.Should().ContainSingle().Subject;
    }

    private static async Task<RecordedCommand> FamiliarCommandAsync(string address)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0, scalarFor: _ => false);
        await new LoginAttemptRepository(db).HasSucceededFromAsync(
            Account, address, deviceId: null, TimeSpan.FromDays(30), CancellationToken.None);
        return db.Commands.Should().ContainSingle().Subject;
    }
}
