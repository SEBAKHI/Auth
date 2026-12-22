using System.Reflection;
using System.Text.Json.Nodes;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Modules.AuditLog.EventHandlers;
using Auth_API.Tests.Infrastructure;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using AuditLogEntity = Auth.Domain.Entities.AuditLog;

namespace Auth_API.Tests.StartedActs;

/// <summary>
/// OI-341 T4: the details of an audit row are JSON whatever the names in them hold, with the names and the types the
/// rows had when they were put together as text.
/// </summary>
/// <remarks>Deliberate break, verified red: one handler's details put together as text again.</remarks>
public sealed class AuditDetailsJsonTests
{
    /// <summary>A name as a person may type it: a quotation mark, a backslash, a brace, a line end, Arabic letters.</summary>
    private const string Name = "Rana \"R\" \\ Haddad } {\n رنا";

    private static readonly Guid A = Guid.Parse("6f0a1c52-7a43-4d1f-9a55-0f1f6d1f0a01");
    private static readonly Guid B = Guid.Parse("6f0a1c52-7a43-4d1f-9a55-0f1f6d1f0a02");
    private static readonly Guid C = Guid.Parse("6f0a1c52-7a43-4d1f-9a55-0f1f6d1f0a03");
    private static readonly DateTime At = new(2026, 12, 23, 9, 8, 7, 123, DateTimeKind.Utc);
    private const string AtText = "2026-12-23T09:08:07.1230000Z";

    /// <summary>What one row holds: its details, and its values before and after, null where it has none.</summary>
    private sealed record Row(JsonObject? Details, JsonObject? Before = null, JsonObject? After = null);

    private static readonly Dictionary<Type, List<(INotification Event, Row Row)>> Rows = new()
    {
        [typeof(AccountDeletionCancelledAuditEventHandler)] =
            [(new AccountDeletionCancelledEvent(A, "a@example.com", Name, At), new Row(new() { ["cancelledAtUtc"] = AtText }))],
        [typeof(AccountDeletionCompletedAuditEventHandler)] =
        [
            (new AccountDeletionCompletedEvent(A, "a@example.com", Name, Name, true),
                new Row(new() { ["policyVersion"] = Name, ["externalRevocationFailed"] = true })),
            (new AccountDeletionCompletedEvent(A, "a@example.com", Name, "v1", false),
                new Row(new() { ["policyVersion"] = "v1", ["externalRevocationFailed"] = false })),
        ],
        [typeof(AccountDeletionRequestedAuditEventHandler)] =
            [(new AccountDeletionRequestedEvent(A, "a@example.com", Name, AccountDeletionSource.InApp, At),
                new Row(new() { ["source"] = "InApp", ["graceEndsAtUtc"] = AtText }))],
        [typeof(ApiKeyCreatedAuditEventHandler)] =
            [(new ApiKeyCreatedEvent(A, B, Name, C), new Row(new() { ["applicationId"] = B.ToString(), ["name"] = Name }))],
        [typeof(ApiKeyRevokedAuditEventHandler)] =
            [(new ApiKeyRevokedEvent(A, B, C), new Row(new() { ["applicationId"] = B.ToString() }))],
        [typeof(ApplicationAccessGrantedAuditEventHandler)] =
        [
            (new ApplicationAccessGrantedEvent(A, Name, B, At, C),
                new Row(new() { ["applicationCode"] = Name, ["userId"] = B.ToString(), ["expiresAt"] = AtText })),
            // The word, as every earlier row has it.
            (new ApplicationAccessGrantedEvent(A, "SHOP", B, null, C),
                new Row(new() { ["applicationCode"] = "SHOP", ["userId"] = B.ToString(), ["expiresAt"] = "null" })),
        ],
        [typeof(ApplicationAccessRevokedAuditEventHandler)] =
            [(new ApplicationAccessRevokedEvent(A, Name, B, C), new Row(new() { ["applicationCode"] = Name, ["userId"] = B.ToString() }))],
        [typeof(ApplicationActivationChangedAuditEventHandler)] =
            [(new ApplicationActivationChangedEvent(A, Name, true, C), new Row(new() { ["applicationCode"] = Name }))],
        [typeof(OrganizationOwnershipTransferInitiatedAuditEventHandler)] =
            [(new OrganizationOwnershipTransferInitiatedEvent(A, Name, B, C), new Row(new() { ["targetUserId"] = B.ToString() }))],
        [typeof(OrganizationOwnershipTransferredAuditEventHandler)] =
            [(new OrganizationOwnershipTransferredEvent(A, Name, B, C, B, true),
                new Row(new() { ["viaPlatformScope"] = true }, new() { ["ownerId"] = B.ToString() }, new() { ["ownerId"] = C.ToString() }))],
        [typeof(OrganizationProvisionedForApplicationAuditEventHandler)] =
            [(new OrganizationProvisionedForApplicationEvent(A, B, C, A, false, At),
                new Row(
                    new() { ["organizationCreated"] = false, ["grantAuthority"] = "application-creator-role-setting", ["occurredAtUtc"] = AtText },
                    After: new() { ["applicationId"] = C.ToString(), ["roleId"] = A.ToString() }))],
        [typeof(SystemSettingsUpdatedEventHandler)] =
            [(new SystemSettingsUpdatedEvent(Name, "{}", "{}", A), new Row(new() { ["sectionKey"] = Name }, new(), new()))],
        [typeof(UserCreatedAuditEventHandler)] =
            [(new UserCreatedEvent(A, "a@example.com", Name, Name, B),
                new Row(new() { ["email"] = "a@example.com", ["firstName"] = Name, ["lastName"] = Name }))],
        [typeof(UserHardDeletedAuditEventHandler)] =
            [(new UserHardDeletedEvent(A, "a@example.com", B), new Row(new() { ["email"] = "a@example.com" }))],
    };

    public static TheoryData<string> Handlers => new(Rows.Keys.Select(handler => handler.Name));

    [Theory]
    [MemberData(nameof(Handlers))]
    public async Task TheDetails_AreJson_WithTheNamesAndTypesTheyHad(string name)
    {
        var (handler, rows) = Rows.Single(entry => entry.Key.Name == name);
        foreach (var (published, expected) in rows)
        {
            AuditLogEntity? written = null;
            var log = new Mock<IAuditLogRepository>();
            log.Setup(r => r.CreateAsync(It.IsAny<AuditLogEntity>(), It.IsAny<CancellationToken>()))
                .Callback<AuditLogEntity, CancellationToken>((row, _) => written = row)
                .Returns(Task.CompletedTask);
            var logger = Activator.CreateInstance(typeof(NullLogger<>).MakeGenericType(handler))!;

            await (Task)handler.GetMethod("Handle", BindingFlags.Public | BindingFlags.Instance)!
                .Invoke(Activator.CreateInstance(handler, log.Object, logger), [published, CancellationToken.None])!;

            Same(written!.AdditionalData, expected.Details, "details");
            Same(written.OldValues, expected.Before, "values before");
            Same(written.NewValues, expected.After, "values after");
        }
    }

    private static void Same(string? stored, JsonObject? expected, string part)
    {
        var actual = stored is null ? null : JsonNode.Parse(stored);
        JsonNode.DeepEquals(actual, expected).Should().BeTrue("the {0} are {1}, not {2}", part, expected?.ToJsonString(), stored);
    }

    /// <summary>JSON put together as text breaks on the first quotation mark in a name; every handler serializes it.</summary>
    [Fact]
    public void NoAuditHandler_PutsJsonTogetherAsText()
    {
        var handlers = Directory.GetFiles(
            Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_API", "Modules", "AuditLog", "EventHandlers"), "*.cs");

        handlers.Should().HaveCountGreaterThan(40);
        handlers.Where(file => File.ReadAllText(file) is var source
                && (source.Contains("$\"{{", StringComparison.Ordinal) || source.Contains("$\"\\\"", StringComparison.Ordinal)
                    || source.Contains("\"{\\\"", StringComparison.Ordinal)))
            .Select(Path.GetFileName)
            .Should().BeEmpty();
    }
}
