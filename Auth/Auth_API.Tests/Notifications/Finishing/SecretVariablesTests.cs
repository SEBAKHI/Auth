using System.Text.RegularExpressions;
using Auth.Application.Notifications;
using Auth.Domain.Constants;
using Auth_API.Tests.Infrastructure;

namespace Auth_API.Tests.Notifications.Finishing;

/// <summary>
/// Every variable a message can carry is sorted here by hand: a secret one never reaches a template. A name
/// this file does not know turns the test red, so a new variable cannot be forgotten.
/// </summary>
public class SecretVariablesTests
{
    private static readonly string[] NotSecret =
    [
        "AccountId", "AccountLink", "AccountName", "AfterFailures", "ApplicationName", "AttemptedAt", "Audience", "CancelledAt",
        "ChangeKind", "ChangedAt", "CountryName", "DetectedAt", "DeviceName", "Dormant", "EffectiveDate", "EndedCount",
        "EndedDevices", "ExpirationMinutes", "ExpiresAt", "Factor", "FailedAttempts", "GraceDays", "GraceEndsAt", "InviterName",
        "IpAddress", "LanguageChanged", "LockedUntilUtc", "ManageSecurityLink", "ManageSessionsLink", "NameChanged", "NetworkName",
        "NewCountry", "NewDeviceName", "NewDeviceOnNewNetwork", "NewOwnerName", "OccurredAtUtc", "OperationCode",
        "OrganizationName", "OwnerName", "PasskeyAddedAt", "PasskeyCount", "PasskeyName", "Passkeys", "PasskeysRemoved",
        "PermissionName", "PhoneChanged", "PictureChanged", "PolicyLink", "PolicyVersion", "PreviousOwnerName", "Purpose",
        "Reason", "RecoveryLink", "RemovedAt", "RequestedAt", "ResetPasswordLink", "RoleName", "SecureAccountLink",
        "SessionLimit", "SetAt", "SignInLink", "SignedInAt", "SignedOutAt", "TargetName", "TimeZoneChanged", "UserName",

        // What one entry of the Passkeys list holds.
        "CreatedAt", "LastUsedAt", "Name",
    ];

    private static readonly string[] Secret = ["InvitationLink", "InvitationToken", "OtpCode", "ResetLink"];

    [Fact]
    public void TheListInTheCode_IsTheListHere() =>
        SecretVariables.Links.Concat(SecretVariables.Codes).Should().BeEquivalentTo(Secret);

    [Fact]
    public void EveryVariableOfTheTypeCatalogue_IsSorted()
    {
        var names = Names(TypesSeed(), @"""name"":""(?<name>\w+)""");

        names.Should().HaveCountGreaterThan(60, "the catalogue declares every variable of every type");
        names.Except([.. NotSecret, .. Secret]).Should().BeEmpty("each is secret or not, and only a person can say which");
    }

    /// <summary>
    /// What hides the bodies of a message, and its subject, asks for the type, so every type that carries a
    /// secret is in that list, and no other.
    /// </summary>
    [Fact]
    public void EveryTypeThatCarriesASecret_IsHiddenOnThePageOfSentMessages()
    {
        var types = Regex.Matches(
            TypesSeed(),
            @"'40000000-0000-0000-0000-\d{12}',\s*N'(?<code>[a-z0-9-]+)',\s*N'(?:[^']|'')*',\s*N'(?:[^']|'')*',\s*[01],\s*N'(?<variables>\[(?:[^']|'')*\])'");

        types.Should().HaveCount(Regex.Matches(TypesSeed(), @"INSERT INTO \[dbo\]\.\[NotificationTypes\]").Count).And.HaveCountGreaterThan(25);
        types.Where(type => Names(type.Groups["variables"].Value, @"""name"":""(?<name>\w+)""").Any(SecretVariables.IsSecret))
            .Select(type => type.Groups["code"].Value)
            .Should().BeEquivalentTo(NotificationTypeCodes.SensitiveContentCodes);
    }

    [Fact]
    public void EveryVariableTheCodeFillsIn_IsSorted()
    {
        var senders = ApiSourceScan.ProductionSources()
            .Where(file => Regex.IsMatch(file.Source, @"new NotificationRequest\b|\bvariables\["""))
            .ToList();

        var names = senders.SelectMany(file => Names(file.Source, @"\[""(?<name>[A-Z]\w+)""\]\s*=[^=]")).Distinct().ToList();

        senders.Should().HaveCountGreaterThan(20, "every flow that sends a message builds one of these");
        names.Should().Contain(Secret);
        names.Except([.. NotSecret, .. Secret]).Should().BeEmpty("each is secret or not, and only a person can say which");
    }

    private static string TypesSeed() => File.ReadAllText(Path.Combine(
        ApiSourceScan.SolutionDirectory(), "Auth_DB", "dbo", "Scripts", "SeedData", "10_NotificationTypes.sql"));

    private static List<string> Names(string source, string pattern) =>
        Regex.Matches(source, pattern).Select(match => match.Groups["name"].Value).Distinct().ToList();
}
