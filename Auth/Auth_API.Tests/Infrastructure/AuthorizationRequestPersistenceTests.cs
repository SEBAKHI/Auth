using Auth.Domain.Enums;
using System.Data.Common;
using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Infrastructure;

/// <summary>
/// The pending authorize request table through Dapper (OI-145): what the
/// repository sends and what it reads back. A recording connection stands in for
/// the database, so Dapper builds the real command and parameters and maps a row
/// shaped like the table's into the real DTO. The same statements were run, as
/// written, against a throwaway LocalDB database (see the PR).
/// </summary>
public class AuthorizationRequestPersistenceTests
{
    private static readonly DateTime Now = new(2026, 10, 13, 12, 0, 0, DateTimeKind.Utc);

    private readonly CapturingLogger<AuthorizationRequestRepository> _logger = new();

    private AuthorizationRequestRepository Repository(RecordingDbConnectionFactory db) => new(db, _logger);

    // R1 (OI-326 PR E): an IPv6 network, so both layers count.
    private static readonly PendingRequestCeiling Ceiling =
        new("ip:2001:db8:1:2::/64", "ip48:2001:db8:1::/48", 1_200, 60_000);

    private static AuthorizationRequest Request() => AuthorizationRequest.Create(
        "handle-hash", Guid.NewGuid(), "SHOP", "code", "https://shop.example.com/cb", new string('a', 43), "S256",
        "rp state", "login create", 300, "openid email", createOrganization: true, TimeSpan.FromMinutes(60), Now,
        PresentationHints.From("ar-EG", "dark"), resource: "https://mcp.example.com/mcp");

    private static object Row(Guid id) => new
    {
        Id = id,
        HandleHash = "handle-hash",
        ApplicationId = Guid.NewGuid(),
        ClientId = "SHOP",
        ResponseType = "code",
        RedirectUri = "https://shop.example.com/cb",
        CodeChallenge = new string('a', 43),
        CodeChallengeMethod = "S256",
        State = "rp state",
        Prompt = "login",
        MaxAge = (int?)120,
        Scope = "openid profile",
        CreateOrganization = true,
        CreatedAt = Now,
        ExpiresAt = Now.AddMinutes(60),
        UiLocale = "fa",
        UiTheme = "light",
        Resource = "https://mcp.example.com/mcp"
    };

    [Fact]
    public async Task TryCreateAsync_WritesEveryColumn()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var request = Request();

        await Repository(db).TryCreateAsync(request, Ceiling, CancellationToken.None);

        var command = db.LastCommand!;
        command.CommandText.Should().Contain("INSERT INTO [dbo].[AuthorizationRequests]");
        command.Parameters.Should().HaveCount(23, "the 20 columns, the two ceilings, and the instant the count reads");
        command.Parameters["Id"].Should().Be(request.Id);
        command.Parameters["HandleHash"].Should().Be("handle-hash");
        command.Parameters["ApplicationId"].Should().Be(request.ApplicationId);
        command.Parameters["ClientId"].Should().Be("SHOP");
        command.Parameters["ResponseType"].Should().Be("code");
        command.Parameters["RedirectUri"].Should().Be("https://shop.example.com/cb");
        command.Parameters["CodeChallenge"].Should().Be(new string('a', 43));
        command.Parameters["CodeChallengeMethod"].Should().Be("S256");
        command.Parameters["State"].Should().Be("rp state");
        command.Parameters["Prompt"].Should().Be("login create");
        command.Parameters["MaxAge"].Should().Be(300);
        command.Parameters["Scope"].Should().Be("openid email");
        command.Parameters["CreateOrganization"].Should().Be(true);
        command.Parameters["CreatedAt"].Should().Be(Now);
        command.Parameters["ExpiresAt"].Should().Be(Now.AddMinutes(60));
        command.Parameters["UiLocale"].Should().Be("ar", "the resolved language, never the tags as sent");
        command.Parameters["UiTheme"].Should().Be("dark");
        command.Parameters["Resource"].Should().Be("https://mcp.example.com/mcp", "OI-293 P1: a resume checks it again");
        command.Parameters["SourceKey"].Should().Be("ip:2001:db8:1:2::/64", "R1: where the request counts");
        command.Parameters["SourceWideKey"].Should().Be("ip48:2001:db8:1::/48");
        command.Parameters["Ceiling"].Should().Be(1_200);
        command.Parameters["WideCeiling"].Should().Be(60_000);
        command.Parameters["Now"].Should().Be(Now, "the pending requests live at the request's own instant");
        foreach (var name in command.Parameters.Keys.Except(["Ceiling", "WideCeiling", "Now"]))
        {
            command.CommandText.Should().Contain($"[{name}]").And.Contain($"@{name}");
        }
    }

    [Fact]
    public async Task TryCreateAsync_FirstRemovesMoreExpiredRowsThanItAdds()
    {
        // Every sessionless authorize writes a row, and the daily sweep stops at
        // its per-run ceiling: removing two expired rows per insert keeps the table
        // near the live ones under a spread-out flood, whatever that ceiling.
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var request = Request();

        await Repository(db).TryCreateAsync(request, Ceiling, CancellationToken.None);

        db.Commands.Should().HaveCount(2);
        var purge = db.Commands[0];
        purge.CommandText.Should().Contain("DELETE TOP (@PurgeBatch) FROM [dbo].[AuthorizationRequests] WITH (READPAST)")
            .And.Contain("[ExpiresAt] < @Now");
        purge.Parameters["PurgeBatch"].Should().Be(2);
        purge.Parameters["Now"].Should().Be(Now, "judged on the application's clock, at the insert's own instant");
        db.Commands[1].CommandText.Should().Contain("INSERT INTO [dbo].[AuthorizationRequests]");
    }

    [Fact]
    public async Task TryCreateAsync_PurgeFails_StillStoresTheRequest_AndWarnsWithoutTheHash()
    {
        // F1 (REVIEW 68): the purge is housekeeping. A timeout or a deadlock with the
        // daily sweep must not turn the sign-in it rides on into a 500.
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            throwOn: command => command.CommandText.Contains("DELETE TOP (@PurgeBatch)")
                ? new TestDbException("deadlock victim")
                : null);

        await Repository(db).TryCreateAsync(Request(), Ceiling, CancellationToken.None);

        db.Commands.Should().HaveCount(2);
        db.Commands[1].CommandText.Should().Contain("INSERT INTO [dbo].[AuthorizationRequests]",
            "the insert runs after a failed purge");
        var warning = _logger.Entries.Should().ContainSingle().Subject;
        warning.Level.Should().Be(LogLevel.Warning);
        warning.Exception.Should().BeOfType<TestDbException>();
        (warning.Message + string.Join(" ", warning.Values)).Should().NotContain("handle-hash");
    }

    [Fact]
    public async Task TryCreateAsync_InsertFails_Throws()
    {
        // The request itself is not housekeeping: a row that could not be stored is
        // an error the central handler reports, never a silent fallback to returnTo.
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            throwOn: command => command.CommandText.Contains("INSERT INTO [dbo].[AuthorizationRequests]")
                ? new TestDbException("insert refused")
                : null);

        var act = () => Repository(db).TryCreateAsync(Request(), Ceiling, CancellationToken.None);

        await act.Should().ThrowAsync<TestDbException>();
        _logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task TryCreateAsync_PurgeCancelled_IsNotSwallowed()
    {
        // Cancellation is neither caught nor logged as a failure.
        using var cancelled = new CancellationTokenSource();
        var db = new RecordingDbConnectionFactory(
            affectedRows: 1,
            throwOn: command =>
            {
                if (!command.CommandText.Contains("DELETE TOP (@PurgeBatch)")) return null;
                cancelled.Cancel();
                return new TestDbException("operation cancelled by user");
            });

        var act = () => Repository(db).TryCreateAsync(Request(), Ceiling, cancelled.Token);

        await act.Should().ThrowAsync<TestDbException>();
        db.Commands.Should().ContainSingle("no insert after a cancelled purge");
        _logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task GetLiveByHandleHashAsync_FiltersOnTheHashAndTheGivenInstant_AndMapsTheRow()
    {
        var id = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 0, rowFor: _ => Row(id));

        var request = await Repository(db)
            .GetLiveByHandleHashAsync(FakeCredentialHasher.CandidatesOf(CredentialPurpose.AuthorizationRequestHandle, "handle-hash"), Now, CancellationToken.None);

        var command = db.LastCommand!;
        command.CommandText.Should().Contain("[HandleHash] IN (@Hashes1)")
            .And.Contain("[ExpiresAt] > @Now",
                "an expired handle resumes nothing, judged on the application's clock, not the server's");
        command.Parameters["Hashes1"].Should().Be("handle-hash");
        command.Parameters["Now"].Should().Be(Now);

        request.Should().NotBeNull();
        request!.Id.Should().Be(id);
        request.ClientId.Should().Be("SHOP");
        request.State.Should().Be("rp state");
        request.Prompt.Should().Be("login");
        request.MaxAge.Should().Be(120);
        request.Scope.Should().Be("openid profile");
        request.CreateOrganization.Should().BeTrue();
        request.ExpiresAt.Should().Be(Now.AddMinutes(60));
        request.Hints.Language.Should().Be("fa");
        request.Hints.Theme.Should().Be("light");
        request.Resource.Should().Be("https://mcp.example.com/mcp");
        command.CommandText.Should().Contain("[Resource]", "OI-293 P1: the resume reads the stored resource back");
    }

    [Fact]
    public async Task TryCreateAsync_NoHints_WritesNulls()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var request = AuthorizationRequest.Create(
            "handle-hash", Guid.NewGuid(), "SHOP", "code", "https://shop.example.com/cb", new string('a', 43), "S256",
            null, null, null, "openid", createOrganization: false, TimeSpan.FromMinutes(60), Now);

        await Repository(db).TryCreateAsync(request, Ceiling, CancellationToken.None);

        db.LastCommand!.Parameters["UiLocale"].Should().BeNull();
        db.LastCommand.Parameters["UiTheme"].Should().BeNull();
        db.LastCommand.Parameters["Resource"].Should().BeNull();
    }

    [Fact]
    public async Task GetLiveByHandleHashAsync_RowWithoutHints_ReadsAsNone()
    {
        // A row written before the columns existed, or by a request that named none.
        var id = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 0, rowFor: _ => new
        {
            Id = id,
            HandleHash = "handle-hash",
            ApplicationId = Guid.NewGuid(),
            ClientId = "SHOP",
            ResponseType = "code",
            RedirectUri = "https://shop.example.com/cb",
            CodeChallenge = new string('a', 43),
            CodeChallengeMethod = "S256",
            State = (string?)null,
            Prompt = (string?)null,
            MaxAge = (int?)null,
            Scope = "openid",
            CreateOrganization = false,
            CreatedAt = Now,
            ExpiresAt = Now.AddMinutes(60),
            UiLocale = (string?)null,
            UiTheme = (string?)null,
            Resource = (string?)null
        });

        var request = await Repository(db)
            .GetLiveByHandleHashAsync(FakeCredentialHasher.CandidatesOf(CredentialPurpose.AuthorizationRequestHandle, "handle-hash"), Now, CancellationToken.None);

        request!.Hints.Should().BeSameAs(PresentationHints.None);
        request.Resource.Should().BeNull("a row from before the column, or a request that named none");
    }

    [Fact]
    public async Task GetLiveByHandleHashAsync_NoRow_ReturnsNull()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0);

        var request = await Repository(db)
            .GetLiveByHandleHashAsync(FakeCredentialHasher.CandidatesOf(CredentialPurpose.AuthorizationRequestHandle, "handle-hash"), Now, CancellationToken.None);

        request.Should().BeNull();
    }

    [Fact]
    public async Task ClearCreateOrganizationAsync_ClearsTheOneRow()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var id = Guid.NewGuid();

        await Repository(db).ClearCreateOrganizationAsync(id, CancellationToken.None);

        db.LastCommand!.CommandText.Should().Contain("[CreateOrganization] = 0").And.Contain("WHERE [Id] = @Id");
        db.LastCommand.Parameters["Id"].Should().Be(id);
    }

    [Fact]
    public async Task CleanupExpiredAsync_DeletesOneBoundedBatchByExpiry()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 7);

        var deleted = await Repository(db)
            .CleanupExpiredAsync(Now, 500, CancellationToken.None);

        deleted.Should().Be(7);
        db.LastCommand!.CommandText.Should().Contain("DELETE TOP (@BatchSize) FROM [dbo].[AuthorizationRequests]")
            .And.Contain("[ExpiresAt] < @OlderThan");
        db.LastCommand.Parameters["BatchSize"].Should().Be(500);
        db.LastCommand.Parameters["OlderThan"].Should().Be(Now);
    }

    [Fact]
    public void TheEntity_IsLiveUntilItsExpiry_AndBelongsToItsOwnClientOnly()
    {
        var request = Request();

        request.IsLive(Now).Should().BeTrue();
        request.IsLive(Now.AddMinutes(60)).Should().BeFalse("expiry is fixed at creation and never slides");
        request.IsFor("SHOP").Should().BeTrue();
        request.IsFor("shop").Should().BeFalse();
        request.IsFor(null).Should().BeFalse();

        request.DropOrganizationRequest();
        request.CreateOrganization.Should().BeFalse();
    }

    [Fact]
    public void TheEntity_RefusesAProgrammingError()
    {
        var create = () => AuthorizationRequest.Create(
            "", Guid.NewGuid(), "SHOP", "code", "https://shop.example.com/cb", new string('a', 43), "S256",
            null, null, null, "openid", createOrganization: false, TimeSpan.FromMinutes(60), Now);
        var noLifetime = () => AuthorizationRequest.Create(
            "hash", Guid.NewGuid(), "SHOP", "code", "https://shop.example.com/cb", new string('a', 43), "S256",
            null, null, null, "openid", createOrganization: false, TimeSpan.Zero, Now);

        create.Should().Throw<ArgumentException>();
        noLifetime.Should().Throw<ArgumentOutOfRangeException>();
    }

    #region R1 (OI-326 PR E): T-E5 the ceiling at the insert, T-E6 the completion

    /// <summary>
    /// T-E5: the one insert counts the live pending requests of the source's partition and of its /48, and
    /// stores the request only under both ceilings; nothing is counted apart from it. Pinned whole (review of
    /// #233, R2-6), so no reordering of its names passes. Deliberate breaks: drop the /48's count; swap the two
    /// ceilings; red.
    /// </summary>
    [Fact]
    public async Task TryCreateAsync_CountsBothLayers_InTheInsertItself()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);

        var refusal = await Repository(db).TryCreateAsync(Request(), Ceiling, CancellationToken.None);

        refusal.Should().BeNull("stored");
        db.Commands.Should().HaveCount(2, "the purge, then the one statement that counts and inserts");
        LockSql.Normalize(db.Commands[1].CommandText).Should().Be(
            "INSERT INTO dbo.AuthorizationRequests ( Id, HandleHash, ApplicationId, ClientId, ResponseType, " +
            "RedirectUri, CodeChallenge, CodeChallengeMethod, State, Prompt, MaxAge, Scope, CreateOrganization, CreatedAt, ExpiresAt, " +
            "UiLocale, UiTheme, Resource, SourceKey, SourceWideKey ) " +
            "SELECT @Id, @HandleHash, @ApplicationId, @ClientId, @ResponseType, " +
            "@RedirectUri, @CodeChallenge, @CodeChallengeMethod, @State, @Prompt, @MaxAge, @Scope, @CreateOrganization, @CreatedAt, @ExpiresAt, " +
            "@UiLocale, @UiTheme, @Resource, @SourceKey, @SourceWideKey " +
            "WHERE (SELECT COUNT(1) FROM dbo.AuthorizationRequests " +
            "WHERE SourceKey = @SourceKey AND CompletedByUserId IS NULL AND ExpiresAt > @Now) < @Ceiling " +
            "AND (@SourceWideKey IS NULL OR (SELECT COUNT(1) FROM dbo.AuthorizationRequests " +
            "WHERE SourceWideKey = @SourceWideKey AND CompletedByUserId IS NULL AND ExpiresAt > @Now) < @WideCeiling)",
            "the network's live pending requests and its /48's, which an IPv4 network has none of; a completed one counts on its person");
    }

    /// <summary>
    /// T-E5: a refused insert stores nothing, and the wait is until the full layer frees a place: the network
    /// refuses first, the /48 only when the network had room, and when both are full a place is free in both
    /// after the later of the two waits. The read is pinned whole (review of #233, R2-4 and R2-6): a layer's wait
    /// is the expiry of its C-th newest live pending request, its oldest when it holds exactly C, which the
    /// LocalDB run checks with more than C. Deliberate breaks: the oldest of all; the layers' bits swapped; red.
    /// </summary>
    [Theory]
    [InlineData(new[] { false }, new[] { 13 }, 13, false)]
    [InlineData(new[] { true }, new[] { 7 }, 7, true)]
    [InlineData(new[] { false, true }, new[] { 13, 21 }, 21, false)]
    public async Task TryCreateAsync_Refused_WaitsUntilTheFullLayerFreesAPlace(
        bool[] wideLayers, int[] minutes, int waitMinutes, bool onWideLayer)
    {
        var rows = wideLayers.Select((wide, index) => (object)new { WideLayer = wide, OldestExpiresAt = Now.AddMinutes(minutes[index]) }).ToArray();
        var db = new RecordingDbConnectionFactory(
            affectedRows: 0,
            rowFor: command => command.CommandText.Contains("HAVING COUNT(1)") ? new RowSet(rows) : null);

        var refusal = await Repository(db).TryCreateAsync(Request(), Ceiling, CancellationToken.None);

        refusal.Should().Be(new PendingRequestRefusal(Now.AddMinutes(waitMinutes), onWideLayer));
        refusal!.RetryAtUtc.Kind.Should().Be(DateTimeKind.Utc, "a wait is measured against the application's clock");
        var read = db.Commands.Should().HaveCount(3).And.Subject.Last();
        LockSql.Normalize(read.CommandText).Should().Be(
            "SELECT CAST(0 AS BIT) AS WideLayer, MIN(ExpiresAt) AS OldestExpiresAt " +
            "FROM (SELECT TOP (@Ceiling) ExpiresAt FROM dbo.AuthorizationRequests " +
            "WHERE SourceKey = @SourceKey AND CompletedByUserId IS NULL AND ExpiresAt > @Now " +
            "ORDER BY ExpiresAt DESC) AS Newest HAVING COUNT(1) >= @Ceiling " +
            "UNION ALL " +
            "SELECT CAST(1 AS BIT), MIN(ExpiresAt) " +
            "FROM (SELECT TOP (@WideCeiling) ExpiresAt FROM dbo.AuthorizationRequests " +
            "WHERE SourceWideKey = @SourceWideKey AND CompletedByUserId IS NULL AND ExpiresAt > @Now " +
            "ORDER BY ExpiresAt DESC) AS WideNewest HAVING COUNT(1) >= @WideCeiling",
            "the network's layer, then the /48's, each read at most C rows deep");
        read.Parameters["Now"].Should().Be(Now);
        read.Parameters["Ceiling"].Should().Be(1_200);
        read.Parameters["WideCeiling"].Should().Be(60_000);
    }

    [Fact]
    public async Task TryCreateAsync_RefusedButAPlaceFreedSince_WaitsNothing()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0);

        var refusal = await Repository(db).TryCreateAsync(Request(), Ceiling, CancellationToken.None);

        refusal.Should().Be(new PendingRequestRefusal(Now, OnWideLayer: false), "nothing is full any more: try again now");
    }

    /// <summary>
    /// T-E6: the request counts on the person whose sign-in completed it while that person has room, and
    /// keeps its first person. It leaves its source's keys in the same statement (review of #233, R2-3), so no
    /// pending count reads it again. Deliberate breaks: move it whatever the person holds; keep the keys; red.
    /// </summary>
    [Fact]
    public async Task CompleteAsync_MovesTheRequestToItsPerson_OnlyUnderTheirCeiling()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var id = Guid.NewGuid();
        var person = Guid.NewGuid();

        await Repository(db).CompleteAsync(id, person, 1_200, Now, CancellationToken.None);

        var command = db.Commands.Should().ContainSingle().Subject;
        LockSql.Normalize(command.CommandText).Should().Be(
            "UPDATE dbo.AuthorizationRequests SET CompletedByUserId = @UserId, SourceKey = NULL, SourceWideKey = NULL " +
            "WHERE Id = @Id AND CompletedByUserId IS NULL " +
            "AND (SELECT COUNT(1) FROM dbo.AuthorizationRequests WHERE CompletedByUserId = @UserId AND ExpiresAt > @Now) < @Ceiling");
        command.Parameters["Id"].Should().Be(id);
        command.Parameters["UserId"].Should().Be(person);
        command.Parameters["Ceiling"].Should().Be(1_200);
        command.Parameters["Now"].Should().Be(Now);
    }

    /// <summary>T-E6: a failed completion leaves the request on its source and never fails the sign-in.</summary>
    [Fact]
    public async Task CompleteAsync_DatabaseFails_KeepsTheSignIn_AndWarnsWithTheRequestsIdAlone()
    {
        var id = Guid.NewGuid();
        var db = new RecordingDbConnectionFactory(affectedRows: 1, throwOn: _ => new TestDbException("deadlock victim"));

        var act = () => Repository(db).CompleteAsync(id, Guid.NewGuid(), 1_200, Now, CancellationToken.None);

        await act.Should().NotThrowAsync();
        var warning = _logger.Entries.Should().ContainSingle().Subject;
        warning.Level.Should().Be(LogLevel.Warning);
        warning.Values.Should().Contain(id.ToString());
    }

    /// <summary>
    /// T-E6 (review of #233, finding 4): a pool with no connection to give fails no sign-in either, since the
    /// code is already issued. Deliberate break: open the connection outside the guarded block; red.
    /// </summary>
    [Fact]
    public async Task CompleteAsync_NoConnectionToBeHad_KeepsTheSignIn_AndWarns()
    {
        var repository = new AuthorizationRequestRepository(new UnopenableConnections(), _logger);

        var act = () => repository.CompleteAsync(Guid.NewGuid(), Guid.NewGuid(), 1_200, Now, CancellationToken.None);

        await act.Should().NotThrowAsync();
        _logger.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Warning);
    }

    /// <summary>A pool that has no connection to give, as SqlClient reports it.</summary>
    private sealed class UnopenableConnections : IDbConnectionFactory
    {
        public Task<System.Data.IDbConnection> CreateConnectionAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "Timeout expired. The timeout period elapsed prior to obtaining a connection from the pool.");
    }

    [Fact]
    public async Task CompleteAsync_Cancelled_IsNotSwallowed()
    {
        using var cancelled = new CancellationTokenSource();
        var db = new RecordingDbConnectionFactory(affectedRows: 1, throwOn: _ =>
        {
            cancelled.Cancel();
            return new TestDbException("operation cancelled by user");
        });

        var act = () => Repository(db).CompleteAsync(Guid.NewGuid(), Guid.NewGuid(), 1_200, Now, cancelled.Token);

        await act.Should().ThrowAsync<TestDbException>();
        _logger.Entries.Should().BeEmpty();
    }

    #endregion

    private sealed class TestDbException(string message) : DbException(message);
}
