using Auth.Application.Features.ApiKeys.CreateApiKey;
using Auth.Application.Features.ApiKeys.RevokeApiKey;
using Auth.Application.Features.Applications.CreateApplication;
using Auth.Application.Features.Authentication.Login;
using Auth.Application.Features.Organizations.CreateOrganization;
using Auth.Application.Features.Organizations.RegisterWithInvitation;
using Auth.Application.Features.Permissions.CreatePermission;
using Auth.Application.Features.PrivacyPolicy.CreatePrivacyPolicyVersion;
using Auth.Application.Features.PrivacyPolicy.UpdatePrivacyPolicyVersion;
using Auth.Application.Features.WebhookKeys.CreateWebhookKey;
using Auth.Application.Features.WebhookKeys.RevokeWebhookKey;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth.Infrastructure.Persistence;
using Auth_API.Tests.Helpers;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.Validators;

/// <summary>
/// No act faults because a text is longer than its column (S14): a text a person sends is accepted up to its rule's
/// length, and answered with its own code above it; the reason of a revocation and the rendered subject of a message are
/// cut to their columns instead, so no revocation and no message fails on them.
/// </summary>
/// <remarks>
/// Deliberate breaks, each seen red here: each rule taken out; a rule or the permission code itself longer than the
/// column; an application's code of any format; a reason or a subject written uncut.
/// </remarks>
public sealed class ColumnLengthTests
{
    private static readonly DateTime Effective = new(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    #region Texts with a rule

    [Fact]
    public void TheSignInsAddress_HasTheRuleOfEveryOtherAddress()
    {
        Codes(new LoginCommandValidator(), SignIn(Address(254))).Should().BeEmpty();
        Codes(new LoginCommandValidator(), SignIn(Address(255))).Should().Equal(EmailErrors.TooLong.Code);

        static string Address(int length) => new string('a', length - "@example.com".Length) + "@example.com";
        static LoginCommand SignIn(string email) => new(email, "a password", "203.0.113.7", "a browser");
    }

    [Fact]
    public void AnOrganizationsLogoAddress_IsAtMostItsColumnsLength()
    {
        Codes(new CreateOrganizationCommandValidator(), WithLogo(500)).Should().BeEmpty();
        Codes(new CreateOrganizationCommandValidator(), WithLogo(501)).Should().Equal(OrganizationErrors.LogoUrlTooLong.Code);
        Codes(new CreateOrganizationCommandValidator(), WithLogo(500) with { LogoUrl = null }).Should().BeEmpty("a logo is optional");

        static CreateOrganizationCommand WithLogo(int length) =>
            new("acme", "Acme", "owner@example.com", LogoUrl: "https://example.com/".PadRight(length, 'a'));
    }

    /// <summary>The rule of every other door that takes a time zone: a name of the time zone database.</summary>
    [Fact]
    public void AnInvitedPersonsTimeZone_HasTheRuleOfEveryOtherDoor()
    {
        Codes(new RegisterWithInvitationCommandValidator(), From("America/Argentina/ComodRivadavia")).Should().BeEmpty();
        Codes(new RegisterWithInvitationCommandValidator(), From(null)).Should().BeEmpty("it is optional");
        Codes(new RegisterWithInvitationCommandValidator(), From("Etc/".PadRight(51, 'a'))).Should().Equal(UserErrors.TimeZoneInvalid.Code);
        Codes(new RegisterWithInvitationCommandValidator(), From("Arab Standard Time")).Should().Equal(UserErrors.TimeZoneInvalid.Code);

        static RegisterWithInvitationCommand From(string? timeZone) =>
            new("a-token", "a long enough password", "Ada", "Lovelace", TimeZone: timeZone);
    }

    [Fact]
    public void APolicyVersionsNote_IsAtMostItsColumnsLength_ToRecordAndToChange()
    {
        Codes(new CreatePrivacyPolicyVersionCommandValidator(), new("2027.01", Effective, Note(1000))).Should().BeEmpty();
        Codes(new CreatePrivacyPolicyVersionCommandValidator(), new("2027.01", Effective, null)).Should().BeEmpty("it is optional");
        Codes(new CreatePrivacyPolicyVersionCommandValidator(), new("2027.01", Effective, Note(1001)))
            .Should().Equal(PrivacyPolicyErrors.ChangeNoteTooLong.Code);

        Codes(new UpdatePrivacyPolicyVersionCommandValidator(), new("2027.01", Effective, Note(1000))).Should().BeEmpty();
        Codes(new UpdatePrivacyPolicyVersionCommandValidator(), new("2027.01", Effective, Note(1001)))
            .Should().Equal(PrivacyPolicyErrors.ChangeNoteTooLong.Code);

        static string Note(int length) => new('n', length);
    }

    [Theory]
    [InlineData("2027.02", true)]
    [InlineData("2027.2", false)]
    [InlineData("2027.02.01", false)]
    [InlineData("a much longer name than the twenty characters of its column", false)]
    [InlineData("2027.02\n", false)]
    public void APolicyVersionsName_HasOneForm_ToRecordAndToChange(string name, bool accepted)
    {
        string[] expected = accepted ? [] : [PrivacyPolicyErrors.VersionInvalidFormat.Code];

        Codes(new CreatePrivacyPolicyVersionCommandValidator(), new(name, Effective, null)).Should().Equal(expected);
        Codes(new UpdatePrivacyPolicyVersionCommandValidator(), new("2027.01", Effective, null) { NewVersion = name }).Should().Equal(expected);
    }

    /// <summary>A save that does not rename keeps the name the version has, whatever its form.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("the-first-one")]
    public void AVersionThatKeepsItsName_IsNotAskedForTheForm(string? newVersion) =>
        Codes(new UpdatePrivacyPolicyVersionCommandValidator(), new("the-first-one", Effective, null) { NewVersion = newVersion })
            .Should().BeEmpty();

    /// <summary>An application's code is shorter than a role's, and one failure names its own length.</summary>
    [Theory]
    [InlineData(50)]
    [InlineData(51, "Application.CodeTooLong")]
    [InlineData(101, "Application.CodeTooLong")]
    public void AnApplicationsCode_IsAtMostItsColumnsLength(int length, params string[] codes) =>
        Codes(new CreateApplicationCommandValidator(), new(new string('A', length), "Shop")).Should().Equal(codes);

    [Theory]
    [InlineData("", "Code.Required", "Code.InvalidFormat")]
    [InlineData("MY SHOP", "Code.InvalidFormat")]
    public void AnApplicationsCode_HasTheFormatOfEveryCode(string code, params string[] codes) =>
        Codes(new CreateApplicationCommandValidator(), new(code, "Shop")).Should().Equal(codes);

    /// <summary>By the rule of the request, and by the permission code itself.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(101, "PermissionCode.TooLong")]
    public void APermissionsCode_IsAtMostItsColumnsLength(int length, params string[] codes)
    {
        var code = new string('a', length);

        Codes(new CreatePermissionCommandValidator(), new(Guid.NewGuid(), code, "Read")).Should().Equal(codes);
        PermissionCode.Create(code).ErrorsOrEmptyList.ConvertAll(error => error.Code).Should().Equal(codes);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(21, "Environment.TooLong")]
    public void AKeysEnvironment_IsAtMostItsColumnsLength_ForBothKindsOfKeys(int length, params string[] codes)
    {
        var environment = new string('e', length);

        Codes(new CreateApiKeyCommandValidator(), new(Guid.NewGuid(), "key", Environment: environment, PermissionIds: [Guid.NewGuid()])).Should().Equal(codes);
        Codes(new CreateWebhookKeyCommandValidator(), new(Guid.NewGuid(), "key", "https://example.com/hook", Environment: environment)).Should().Equal(codes);
    }

    #endregion

    #region A text the server makes

    /// <summary>A design's own subject fits its column; with the names it carries it may not, and the message is still sent.</summary>
    [Theory]
    [InlineData(500, 500)]
    [InlineData(501, 500)]
    [InlineData(900, 500)]
    public void ARenderedSubject_IsCutToItsColumn(int rendered, int stored) =>
        NotificationOutboxMessage.Create(
                "organization-invitation", NotificationChannelType.Email, null, "ada@example.com", null, null, "en",
                null, null, null, new string('s', rendered), "<p>Body</p>", null, null)
            .Subject.Should().Be(new string('s', stored));

    #endregion

    #region The reason of a revocation

    [Theory]
    [InlineData(200, 200)]
    [InlineData(201, 200)]
    [InlineData(5_000, 200)]
    public async Task AnApiKeysRevocation_Succeeds_WithItsReasonCutToTheColumn(int sent, int stored)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var key = TestHelpers.CreateApiKey();
        var keys = new Mock<IApiKeyRepository>();
        keys.Setup(r => r.GetByIdAsync(key.Id, It.IsAny<CancellationToken>())).ReturnsAsync(key);
        keys.Setup(r => r.UpdateAsync(It.IsAny<ApiKey>(), It.IsAny<CancellationToken>()))
            .Returns((ApiKey changed, CancellationToken cancellationToken) => new ApiKeyRepository(db).UpdateAsync(changed, cancellationToken));

        var revoked = await new RevokeApiKeyCommandHandler(keys.Object, Mock.Of<IPublisher>(), NullLogger<RevokeApiKeyCommandHandler>.Instance)
            .Handle(new RevokeApiKeyCommand(key.Id, new string('r', sent)) { RevokedBy = Guid.NewGuid() }, CancellationToken.None);

        revoked.IsError.Should().BeFalse();
        ReasonWritten(db).Should().Be(new string('r', stored));
    }

    [Theory]
    [InlineData(200, 200)]
    [InlineData(201, 200)]
    [InlineData(5_000, 200)]
    public async Task AWebhookKeysRevocation_Succeeds_WithItsReasonCutToTheColumn(int sent, int stored)
    {
        var db = new RecordingDbConnectionFactory(affectedRows: 1);
        var key = TestHelpers.CreateWebhookKey();
        var keys = new Mock<IWebhookKeyRepository>();
        keys.Setup(r => r.GetByIdAsync(key.Id, It.IsAny<CancellationToken>())).ReturnsAsync(key);
        keys.Setup(r => r.UpdateAsync(It.IsAny<WebhookKey>(), It.IsAny<CancellationToken>()))
            .Returns((WebhookKey changed, CancellationToken cancellationToken) => new WebhookKeyRepository(db).UpdateAsync(changed, cancellationToken));
        var command = new RevokeWebhookKeyCommand(key.Id, new string('r', sent)) { RevokedBy = Guid.NewGuid() };

        Codes(new RevokeWebhookKeyCommandValidator(), command).Should().BeEmpty("a long reason refuses no revocation");
        var revoked = await new RevokeWebhookKeyCommandHandler(keys.Object, Mock.Of<IPublisher>(), NullLogger<RevokeWebhookKeyCommandHandler>.Instance)
            .Handle(command, CancellationToken.None);

        revoked.IsError.Should().BeFalse();
        ReasonWritten(db).Should().Be(new string('r', stored));
    }

    #endregion

    private static object? ReasonWritten(RecordingDbConnectionFactory db)
    {
        db.LastCommand!.CommandText.Should().Contain("[RevokeReason] = @RevokeReason");
        return db.LastCommand.Parameters["RevokeReason"];
    }

    private static List<string> Codes<T>(AbstractValidator<T> validator, T request) =>
        validator.Validate(request).Errors.ConvertAll(failure => failure.ErrorCode);
}
