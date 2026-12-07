using System.Data;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Auth.Application.Configuration;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth.Infrastructure.Persistence;
using Auth_API.Modules.Authentication.EventHandlers;
using Auth_API.Tests.Helpers;
using MediatR;
using Microsoft.Extensions.Logging;
using static Auth_API.Tests.Authentication.SignInRisk.SignInRiskTestData;

namespace Auth_API.Tests.Authentication.SignInRisk;

/// <summary>
/// S25 PR C (ARR-0801, T-C3): at most one unusual-sign-in email per person per hour, read
/// from the delivery log (durable, no state in memory, no schema, no setting), with its own
/// short bound, fail-open: a read that fails or runs out answers "not held", and the email
/// goes. A held email is still raised for its audit row.
/// </summary>
/// <remarks>
/// Deliberate breaks, each seen red: fail closed (answer "held" when the read fails); loosen
/// the read's bound to 2 s; measure the window as two hours; drop the recipient from the query.
/// </remarks>
public class UnusualSignInFloorTests
{
    private readonly DeliveryLog _log = new();
    private readonly CapturingLogger<SignInRiskEventHandler> _lines = new();
    private readonly List<INotification> _published = [];
    private readonly Mock<IPublisher> _publisher = new();

    public UnusualSignInFloorTests()
    {
        _publisher
            .Setup(p => p.Publish(It.IsAny<INotification>(), It.IsAny<CancellationToken>()))
            .Callback<INotification, CancellationToken>((notification, _) => _published.Add(notification))
            .Returns(Task.CompletedTask);
    }

    private SignInRiskEventHandler Handler() => SignInRiskHandOver.Handler(
        _publisher.Object,
        new RiskSettings { Mode = "Notify" },
        reads: new UnusualHistory(),
        outbox: _log,
        log: _lines);

    /// <summary>An unusual sign-in (a new country) whose new-device notice is due.</summary>
    private static SignInSucceededEvent Unusual() => SignIn(Paris, novelty: DeviceNovelty.New, alertEligible: true);

    private bool EmailWent() =>
        _published.OfType<UnusualSignInDetectedEvent>().Single() is { EmailHeld: false }
        && !_published.OfType<NewDeviceSignInEvent>().Any();

    [Fact]
    public async Task AnEmail59MinutesBefore_HoldsThisOne()
    {
        var signIn = Unusual();
        _log.Add(NotificationTypeCodes.UnusualSignIn, signIn.UserId, signIn.SignInAt.AddMinutes(-59));

        await Handler().Handle(signIn, CancellationToken.None);

        _published.OfType<UnusualSignInDetectedEvent>().Should().ContainSingle().Which.EmailHeld.Should().BeTrue();
        _published.OfType<NewDeviceSignInEvent>().Should().ContainSingle("the held email's sign-in keeps its new-device notice");
        _log.Since.Should().Equal(signIn.SignInAt - SignInRiskEventHandler.UnusualEmailFloor);
        SignInRiskEventHandler.UnusualEmailFloor.Should().Be(TimeSpan.FromMinutes(60));
    }

    [Fact]
    public async Task AnEmail61MinutesBefore_DoesNotHoldThisOne()
    {
        var signIn = Unusual();
        _log.Add(NotificationTypeCodes.UnusualSignIn, signIn.UserId, signIn.SignInAt.AddMinutes(-61));

        await Handler().Handle(signIn, CancellationToken.None);

        EmailWent().Should().BeTrue();
    }

    [Fact]
    public async Task AnotherPersonsEmail_OrAnotherTypesEmail_DoesNotHoldThisOne()
    {
        var signIn = Unusual();
        _log.Add(NotificationTypeCodes.UnusualSignIn, Guid.NewGuid(), signIn.SignInAt.AddMinutes(-5));
        _log.Add(NotificationTypeCodes.NewDeviceSignIn, signIn.UserId, signIn.SignInAt.AddMinutes(-5));

        await Handler().Handle(signIn, CancellationToken.None);

        EmailWent().Should().BeTrue();
    }

    [Fact]
    public async Task AnEmailThatDiedAtDelivery_DoesNotHoldThisOne()
    {
        // REVIEW 211 F6: a notice that never reached its owner must not silence the next one.
        // The query's own predicate is pinned by the exact statement below.
        var signIn = Unusual();
        _log.Add(NotificationTypeCodes.UnusualSignIn, signIn.UserId, signIn.SignInAt.AddMinutes(-5), NotificationDeliveryStatus.Dead);

        await Handler().Handle(signIn, CancellationToken.None);

        EmailWent().Should().BeTrue();
        ((int)NotificationDeliveryStatus.Dead).Should().Be(4, "the statement excludes Status 4");
    }

    [Fact]
    public async Task AReadThatFails_SendsTheEmail_AndSaysSoOnce()
    {
        _log.Throw = new InvalidOperationException("the database is gone");

        await Handler().Handle(Unusual(), CancellationToken.None);

        EmailWent().Should().BeTrue("fail-open: a missed hold is one extra email, a false hold is a silent sign-in");
        var line = _lines.Entries.Should().ContainSingle(e => e.Message.Contains("unusual-sign-in email", StringComparison.Ordinal)).Subject;
        line.Level.Should().Be(LogLevel.Warning);
        line.Values.Should().Contain("Failed");
        line.Message.Should().NotContain("risk.", "no new event code (T-C5)");
    }

    [Fact]
    public async Task AReadThatNeverAnswers_IsCutAtItsBound_AndTheEmailGoes()
    {
        _log.NeverAnswer = true;
        // Built, and its mocks generated, before the clock starts: only the sign-in's own wait counts.
        var handler = Handler();
        var signIn = Unusual();
        var clock = Stopwatch.StartNew();

        await handler.Handle(signIn, CancellationToken.None);

        clock.Elapsed.Should().BeLessThan(SignInRiskEventHandler.FloorBudget + TimeSpan.FromMilliseconds(400),
            "the sign-in waits the floor's bound and no longer (a loaded runner gets a little slack)");
        SignInRiskEventHandler.FloorBudget.Should().BeLessThanOrEqualTo(TimeSpan.FromMilliseconds(200));
        EmailWent().Should().BeTrue();
        _lines.Entries.Should().ContainSingle(e => e.Message.Contains("unusual-sign-in email", StringComparison.Ordinal))
            .Which.Values.Should().Contain("TimedOut");
        _log.Token.CanBeCanceled.Should().BeTrue("the read is given its bound");
    }

    [Fact]
    public async Task TheRepository_AsksForTheTypeAndThePerson_FromTheWindowsStart_AsDateTime2()
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 0, scalarFor: _ => true);
        var userId = Guid.NewGuid();
        var since = new DateTime(2026, 12, 7, 11, 0, 0, 123, DateTimeKind.Utc);

        var held = await new NotificationOutboxRepository(db)
            .HasMessageSinceAsync(NotificationTypeCodes.UnusualSignIn, userId, since, CancellationToken.None);

        held.Should().BeTrue();
        var command = db.Commands.Should().ContainSingle().Subject;
        command.CommandText.Should().Be(NotificationOutboxRepository.MessageSinceSql);
        command.Parameters["NotificationTypeCode"].Should().Be("unusual-sign-in");
        command.Parameters["RecipientUserId"].Should().Be(userId);
        command.Parameters["Since"].Should().Be(since);
        command.ParameterTypes["Since"].Should().Be(DbType.DateTime2, "a row written in the same millisecond must not round out of the window");

        // REVIEW 211 F2: the whole statement, operators included: an AND turned into an OR
        // would let anyone's unusual email of the last hour hold everyone's.
        Regex.Replace(NotificationOutboxRepository.MessageSinceSql, @"\s+", " ").Trim().Should().Be(
            "SELECT CASE WHEN EXISTS ( SELECT 1 FROM [dbo].[NotificationOutbox] WHERE [CreatedAt] >= @Since"
            + " AND [NotificationTypeCode] = @NotificationTypeCode AND [RecipientUserId] = @RecipientUserId"
            + " AND [Status] <> 4 ) THEN 1 ELSE 0 END",
            "the newest rows only (IX_NotificationOutbox_CreatedAt), of this type, for this person, never a Dead one");

        var repository = MethodBody(File.ReadAllText(Path.Combine(
            Infrastructure.ApiSourceScan.SolutionDirectory(), "Auth.Infrastructure", "Persistence", "NotificationOutboxRepository.cs")));
        repository.Should().Contain("CreateConnectionAsync(cancellationToken)")
            .And.Contain("cancellationToken: cancellationToken")
            .And.NotContain("commandTimeout", "the caller's bound is the one budget");
    }

    private static string MethodBody(string source)
    {
        var start = source.IndexOf("public async Task<bool> HasMessageSinceAsync(", StringComparison.Ordinal);
        start.Should().BePositive();
        var end = source.IndexOf("public async", start + 1, StringComparison.Ordinal);
        return end < 0 ? source[start..] : source[start..end];
    }

    /// <summary>A sign-in from a new country: the account signs in from Germany only.</summary>
    private sealed class UnusualHistory : ISignInRiskReadRepository
    {
        public Task<DateTime?> GetLatestOtherSessionActivityAsync(Guid userId, Guid excludedSessionId, CancellationToken cancellationToken) =>
            Task.FromResult<DateTime?>(null);

        public Task<Auth.Domain.ReadModels.Authentication.SignInAttemptEvidence> GetAttemptEvidenceAsync(
            Auth.Domain.ReadModels.Authentication.SignInAttemptQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(History(Berlin));
    }

    /// <summary>The delivery log, as rows of a type, a recipient, a time and a status, answering the floor's question.</summary>
    private sealed class DeliveryLog : INotificationOutboxRepository
    {
        private readonly List<(string Type, Guid Recipient, DateTime CreatedAt, NotificationDeliveryStatus Status)> _rows = [];

        public Exception? Throw { get; set; }
        public bool NeverAnswer { get; set; }
        public List<DateTime> Since { get; } = [];
        public CancellationToken Token { get; private set; }

        public void Add(string type, Guid recipient, DateTime createdAt, NotificationDeliveryStatus status = NotificationDeliveryStatus.Sent) =>
            _rows.Add((type, recipient, createdAt, status));

        public Task<bool> HasMessageSinceAsync(string notificationTypeCode, Guid recipientUserId, DateTime sinceUtc, CancellationToken cancellationToken)
        {
            Since.Add(sinceUtc);
            Token = cancellationToken;
            if (Throw is { } fault)
            {
                return Task.FromException<bool>(fault);
            }

            if (NeverAnswer)
            {
                // Ignores its token, as a command on a broken connection can.
                return new TaskCompletionSource<bool>().Task;
            }

            return Task.FromResult(_rows.Any(row =>
                row.Type == notificationTypeCode && row.Recipient == recipientUserId && row.CreatedAt >= sinceUtc
                && row.Status != NotificationDeliveryStatus.Dead));
        }

        public Task EnqueueAsync(Auth.Domain.Entities.NotificationOutboxMessage message, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<Auth.Domain.Entities.NotificationOutboxMessage>> ClaimBatchAsync(int batchSize, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task MarkSentAsync(Guid id, bool redactBody, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task MarkFailedAsync(Guid id, string error, DateTime nextAttemptAt, int maxAttempts, bool redactBody, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<int> ReclaimStaleAsync(DateTime claimedBefore, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<int> DeleteFinishedOlderThanAsync(DateTime cutoffUtc, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> HasDueWorkAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<(IReadOnlyList<Auth.Domain.ReadModels.Notifications.NotificationOutboxListItem> Messages, int TotalCount)> GetPagedAsync(
            int pageNumber, int pageSize, NotificationDeliveryStatus? status, NotificationChannelType? channel, string? searchTerm,
            string? sortBy, SortDirection sortDirection, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Auth.Domain.Entities.NotificationOutboxMessage?> GetByIdAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Auth.Domain.ReadModels.Notifications.NotificationOutboxStats> GetStatsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> RequeueAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
