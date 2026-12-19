using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.Features.Platform.GetPlatformBranding;
using Auth.Application.Features.Platform.GetPlatformSettings;
using Auth.Application.Features.Platform.UpdatePlatformSettings;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Tests.Helpers;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auth_API.Tests.Administration;

public class GetPlatformBrandingQueryHandlerTests
{
    private readonly Mock<IPlatformSettingsRepository> _settingsRepoMock = new();
    private readonly Mock<IImageUrlComposer> _imageUrlComposerMock = new();
    private readonly GetPlatformBrandingQueryHandler _handler;

    public GetPlatformBrandingQueryHandlerTests()
    {
        _imageUrlComposerMock
            .Setup(c => c.Compose(It.IsAny<string?>()))
            .Returns<string?>(key => key is null ? null : $"/uploads/images/{key}");
        _handler = Handler(new IdentityProviderSettings());
    }

    private GetPlatformBrandingQueryHandler Handler(
        IdentityProviderSettings idpSettings,
        RegistrationSettings? registration = null,
        EmailSettings? email = null,
        PasskeySettings? passkeys = null,
        PasskeyRpIdAtStartup? passkeyRpId = null) => new(
        _settingsRepoMock.Object,
        _imageUrlComposerMock.Object,
        TestHelpers.CreateOptions(idpSettings),
        TestHelpers.CreateOptions(registration ?? new RegistrationSettings()),
        TestHelpers.CreateOptions(email ?? new EmailSettings()),
        TestHelpers.CreateOptions(passkeys ?? new PasskeySettings()),
        passkeyRpId ?? PasskeyRpIdAtStartup.None,
        LoginDesignDoubles.NoneActive(),
        TestHelpers.CreateOptions(new RiskSettings()));

    [Fact]
    public async Task Handle_NoSettingsRow_ReturnsDefaults()
    {
        _settingsRepoMock.Setup(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync((PlatformSettings?)null);

        var result = await _handler.Handle(new GetPlatformBrandingQuery(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.PlatformName.Should().Be(PlatformSettings.DefaultPlatformName);
        result.Value.LogoUrl.Should().BeNull();
        result.Value.LogoUrlDark.Should().BeNull();
    }

    [Fact]
    public async Task Handle_SettingsRowExists_ReturnsStoredBrandingWithComposedLogos()
    {
        var settings = new PlatformSettings(PlatformSettings.SingletonId, "YourBrand Console", "logo.webp", "logo-dark.webp", null, DateTime.UtcNow, Guid.NewGuid());
        _settingsRepoMock.Setup(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(settings);

        var result = await _handler.Handle(new GetPlatformBrandingQuery(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.PlatformName.Should().Be("YourBrand Console");
        result.Value.LogoUrl.Should().Be("/uploads/images/logo.webp");
        result.Value.LogoUrlDark.Should().Be("/uploads/images/logo-dark.webp");
    }

    [Fact]
    public async Task Handle_NoDarkLogo_ReturnsNullDarkLogo()
    {
        var settings = new PlatformSettings(PlatformSettings.SingletonId, "YourBrand Console", "logo.webp", null, null, DateTime.UtcNow, Guid.NewGuid());
        _settingsRepoMock.Setup(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(settings);

        var result = await _handler.Handle(new GetPlatformBrandingQuery(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.LogoUrl.Should().Be("/uploads/images/logo.webp");
        result.Value.LogoUrlDark.Should().BeNull();
    }

    [Theory]
    [InlineData(StaySignedInPolicy.PersonChooses, true)]
    [InlineData(StaySignedInPolicy.AlwaysBrowserSession, false)]
    [InlineData(StaySignedInPolicy.AlwaysStaySignedIn, false)]
    [InlineData((StaySignedInPolicy)7, true)]
    public async Task Handle_OffersStaySignedIn_OnlyWhileThePersonDecides(StaySignedInPolicy mode, bool offered)
    {
        // OI-165: the page learns whether to show the box from this public payload.
        // Only the boolean is published, never the mode.
        _settingsRepoMock.Setup(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync((PlatformSettings?)null);

        var result = await Handler(new IdentityProviderSettings { StaySignedInMode = mode.ToString() })
            .Handle(new GetPlatformBrandingQuery(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.StaySignedInOffered.Should().Be(offered);
    }

    /// <summary>
    /// OI-280 (T-A4, D6 as REVIEW 159 F3 refined it): the sign-in page shapes its first screen by
    /// whether passkeys may run, at the moment it picks the method. True only while the settings
    /// part of the passkey routes' own check holds: the switch on, the process running with an RP
    /// ID, and at least one first-party origin listed, every one covered by that RP ID. Read from
    /// the settings alone, never the database.
    /// </summary>
    /// <remarks>
    /// Deliberate breaks, verified red: the hint computed from <c>Enabled</c> alone (the "on, no
    /// RP ID" row then answers true); and from <c>Enabled</c> and the RP ID alone, as first built
    /// (the rows with no origin, or an origin the RP ID does not cover, then answer true).
    /// </remarks>
    [Theory]
    [InlineData(true, "example.com", "https://app.example.com", true)]
    [InlineData(true, "example.com", "https://example.com,https://app.example.com", true)]
    [InlineData(true, "example.com", "", false)]
    [InlineData(true, "example.com", "https://app.example.org", false)]
    [InlineData(true, "example.com", "https://app.example.com,https://app.example.org", false)]
    [InlineData(true, "", "https://app.example.com", false)]
    [InlineData(false, "example.com", "https://app.example.com", false)]
    [InlineData(false, "", "", false)]
    public async Task Handle_OffersPasskeySignIn_OnlyWhileTheSettingsLetPasskeysRun(
        bool enabled, string rpIdAtStartup, string origins, bool offered)
    {
        _settingsRepoMock.Setup(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync((PlatformSettings?)null);

        var result = await Handler(
                new IdentityProviderSettings
                {
                    // The origins a passkey ceremony may come from: the RP ID must cover every one.
                    FirstPartySpaOrigins = origins.Split(',', StringSplitOptions.RemoveEmptyEntries),
                },
                // The setting's own RP ID is not what runs: the one the process started with is.
                passkeys: new PasskeySettings { Enabled = enabled, RpId = "example.com" },
                passkeyRpId: new PasskeyRpIdAtStartup(rpIdAtStartup))
            .Handle(new GetPlatformBrandingQuery(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.PasskeySignInOffered.Should().Be(offered);
    }
}

public class GetPlatformSettingsQueryHandlerTests
{
    private readonly Mock<IPlatformSettingsRepository> _settingsRepoMock = new();
    private readonly Mock<IUserRepository> _userRepoMock = new();
    private readonly GetPlatformSettingsQueryHandler _handler;

    public GetPlatformSettingsQueryHandlerTests()
    {
        _handler = new GetPlatformSettingsQueryHandler(
            _settingsRepoMock.Object,
            _userRepoMock.Object,
            Mock.Of<IImageUrlComposer>());
    }

    [Fact]
    public async Task Handle_ResolvesModifierName()
    {
        var modifiedBy = Guid.NewGuid();
        var settings = new PlatformSettings(PlatformSettings.SingletonId, "YourBrand Console", null, null, null, DateTime.UtcNow, modifiedBy);
        _settingsRepoMock.Setup(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(settings);
        _userRepoMock.Setup(r => r.GetByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<User> { TestHelpers.CreateUser(id: modifiedBy, firstName: "Platform", lastName: "Admin") });

        var result = await _handler.Handle(new GetPlatformSettingsQuery(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.PlatformName.Should().Be("YourBrand Console");
        result.Value.ModifiedBy.Should().Be(modifiedBy);
        result.Value.ModifiedByName.Should().Be("Platform Admin");
    }
}

public class UpdatePlatformSettingsCommandHandlerTests
{
    private const string PublicBaseUrl = "https://auth.example.com/uploads/images";

    private readonly Mock<IPlatformSettingsRepository> _settingsRepoMock = new();
    private readonly Mock<IUserRepository> _userRepoMock = new();
    private readonly Mock<IImageStorageService> _imageStorageMock = new();
    private readonly Mock<IPublisher> _publisherMock = new();
    private readonly Mock<IUploadedImageRepository> _uploadedImagesMock = new();
    private readonly UpdatePlatformSettingsCommandHandler _handler;

    private const string SomeoneElsesKey = "someone-elses.webp";

    public UpdatePlatformSettingsCommandHandlerTests()
    {
        // Real composer so key normalization (Decompose) is exercised.
        var composer = new ImageUrlComposer(TestHelpers.CreateOptions(
            new ImageStorageSettings { PublicBaseUrl = PublicBaseUrl }));

        // The actor uploaded every key these tests name, except SomeoneElsesKey:
        // the file-cleanup tests below are about replacement, not ownership.
        _uploadedImagesMock
            .Setup(r => r.TryClaimAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _uploadedImagesMock
            .Setup(r => r.TryClaimAsync(SomeoneElsesKey, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        _handler = new UpdatePlatformSettingsCommandHandler(
            _settingsRepoMock.Object,
            _userRepoMock.Object,
            composer,
            _imageStorageMock.Object,
            new ImageReferenceGuard(_uploadedImagesMock.Object, composer),
            new EmailLogoRenditions(
                _settingsRepoMock.Object,
                new Mock<INotificationLayoutRepository>().Object,
                _imageStorageMock.Object,
                new Mock<ILogger<EmailLogoRenditions>>().Object),
            new PlatformTabIcon(_imageStorageMock.Object, new Mock<ILogger<PlatformTabIcon>>().Object),
            _publisherMock.Object,
            new Mock<ILogger<UpdatePlatformSettingsCommandHandler>>().Object);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Handle_AnotherUsersUploadKeyInAnySlot_ReturnsImageNotAvailableAndSavesNothing(int slot)
    {
        SetupExisting(logoUrl: "logo.webp");
        var keys = new string?[] { "logo.webp", null, null };
        keys[slot] = SomeoneElsesKey;

        var result = await _handler.Handle(
            new UpdatePlatformSettingsCommand("Auth Console", keys[0], keys[1], keys[2], Guid.NewGuid()),
            CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be(Auth.Domain.Errors.ImageErrors.NotAvailable.Code);
        _settingsRepoMock.Verify(
            r => r.UpdateAsync(It.IsAny<PlatformSettings>(), It.IsAny<CancellationToken>()), Times.Never());
        _imageStorageMock.Verify(
            s => s.DeleteImageAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task Handle_NewUploadKeys_AreClaimedWithTheActor()
    {
        var updatedBy = Guid.NewGuid();
        SetupExisting();

        var result = await _handler.Handle(
            new UpdatePlatformSettingsCommand(
                "Auth Console", "logo.webp", $"{PublicBaseUrl}/logo-dark.webp", "favicon.webp", updatedBy),
            CancellationToken.None);

        result.IsError.Should().BeFalse();
        _uploadedImagesMock.Verify(r => r.TryClaimAsync("logo.webp", updatedBy, It.IsAny<CancellationToken>()), Times.Once);
        _uploadedImagesMock.Verify(r => r.TryClaimAsync("logo-dark.webp", updatedBy, It.IsAny<CancellationToken>()), Times.Once);
        _uploadedImagesMock.Verify(r => r.TryClaimAsync("favicon.webp", updatedBy, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_UnchangedSlotsRawOrComposed_SaveWithoutAClaim()
    {
        // Renaming the platform resends the three logos as read: none of them
        // may need the renaming administrator to own the file.
        SetupExisting(logoUrl: "logo.webp", logoUrlDark: $"{PublicBaseUrl}/logo-dark.webp", faviconUrl: "favicon.webp");

        var result = await _handler.Handle(
            new UpdatePlatformSettingsCommand(
                "Renamed Console", $"{PublicBaseUrl}/logo.webp", $"{PublicBaseUrl}/logo-dark.webp", "favicon.webp", Guid.NewGuid()),
            CancellationToken.None);

        result.IsError.Should().BeFalse();
        _uploadedImagesMock.Verify(
            r => r.TryClaimAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// Both applications' HTML names the tab icon's stable file, so a save rebuilds it from the
    /// favicon, else the light logo, else the default mark (null). Break: drop the rebuild from
    /// the handler, or build it from FaviconUrl alone.
    /// </summary>
    [Theory]
    [InlineData("favicon.webp", "favicon.webp")]
    [InlineData(null, "logo.webp")]
    public async Task Handle_RebuildsTheTabIconFromTheFaviconElseTheLogo(string? favicon, string expectedSource)
    {
        SetupExisting();

        var result = await _handler.Handle(
            new UpdatePlatformSettingsCommand("Auth Console", "logo.webp", "logo-dark.webp", favicon, Guid.NewGuid()),
            CancellationToken.None);

        result.IsError.Should().BeFalse();
        _imageStorageMock.Verify(
            s => s.EnsureTabIconRenditionAsync(expectedSource, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_NoFaviconNorLogo_RebuildsTheTabIconAsTheDefaultMark()
    {
        SetupExisting(logoUrl: "logo.webp");

        await _handler.Handle(
            new UpdatePlatformSettingsCommand("Auth Console", null, null, null, Guid.NewGuid()),
            CancellationToken.None);

        _imageStorageMock.Verify(
            s => s.EnsureTabIconRenditionAsync(null, It.IsAny<CancellationToken>()), Times.Once);
    }

    private void SetupExisting(string? logoUrl = null, string? logoUrlDark = null, string? faviconUrl = null)
    {
        var existing = new PlatformSettings(PlatformSettings.SingletonId, "Auth Console", logoUrl, logoUrlDark, faviconUrl, null, null);
        _settingsRepoMock.Setup(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(existing);
    }

    [Fact]
    public async Task Handle_PersistsUpdateAndPublishesEvent()
    {
        var updatedBy = Guid.NewGuid();
        SetupExisting();

        var result = await _handler.Handle(
            new UpdatePlatformSettingsCommand("YourBrand Console", "logo.webp", "logo-dark.webp", "favicon.webp", updatedBy),
            CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.PlatformName.Should().Be("YourBrand Console");
        result.Value.ModifiedBy.Should().Be(updatedBy);

        _settingsRepoMock.Verify(
            r => r.UpdateAsync(
                It.Is<PlatformSettings>(s =>
                    s.PlatformName == "YourBrand Console" &&
                    s.LogoUrl == "logo.webp" &&
                    s.LogoUrlDark == "logo-dark.webp" &&
                    s.FaviconUrl == "favicon.webp" &&
                    s.ModifiedBy == updatedBy),
                It.IsAny<CancellationToken>()),
            Times.Once());

        _publisherMock.Verify(
            p => p.Publish(
                It.Is<PlatformSettingsUpdatedEvent>(e =>
                    e.OldPlatformName == "Auth Console" &&
                    e.NewPlatformName == "YourBrand Console" &&
                    e.OldLogoUrl == null &&
                    e.NewLogoUrl == "logo.webp" &&
                    e.OldLogoUrlDark == null &&
                    e.NewLogoUrlDark == "logo-dark.webp" &&
                    e.OldFaviconUrl == null &&
                    e.NewFaviconUrl == "favicon.webp" &&
                    e.UpdatedBy == updatedBy),
                It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task Handle_NoSettingsRow_StartsFromDefaultsAndUpserts()
    {
        _settingsRepoMock.Setup(r => r.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync((PlatformSettings?)null);

        var result = await _handler.Handle(
            new UpdatePlatformSettingsCommand("YourBrand Console", null, null, null, Guid.NewGuid()),
            CancellationToken.None);

        result.IsError.Should().BeFalse();
        _settingsRepoMock.Verify(
            r => r.UpdateAsync(
                It.Is<PlatformSettings>(s => s.Id == PlatformSettings.SingletonId && s.PlatformName == "YourBrand Console"),
                It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task Handle_ReplacedFavicon_DeletesOldFile()
    {
        SetupExisting(faviconUrl: "old-favicon.webp");

        await _handler.Handle(
            new UpdatePlatformSettingsCommand("Auth Console", null, null, "new-favicon.webp", Guid.NewGuid()),
            CancellationToken.None);

        _imageStorageMock.Verify(
            s => s.DeleteImageAsync("old-favicon.webp", It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task Handle_ReplacedLogo_DeletesOldFile()
    {
        SetupExisting(logoUrl: "old.webp");

        await _handler.Handle(
            new UpdatePlatformSettingsCommand("Auth Console", "new.webp", null, null, Guid.NewGuid()),
            CancellationToken.None);

        _imageStorageMock.Verify(
            s => s.DeleteImageAsync("old.webp", It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task Handle_ClearedLogo_DeletesOldFile()
    {
        SetupExisting(logoUrl: "logo.webp", logoUrlDark: "logo-dark.webp");

        await _handler.Handle(
            new UpdatePlatformSettingsCommand("Auth Console", "logo.webp", null, null, Guid.NewGuid()),
            CancellationToken.None);

        _imageStorageMock.Verify(
            s => s.DeleteImageAsync("logo-dark.webp", It.IsAny<CancellationToken>()),
            Times.Once());
        _imageStorageMock.Verify(
            s => s.DeleteImageAsync("logo.webp", It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Fact]
    public async Task Handle_UnchangedLogoKeys_DeletesNothing()
    {
        SetupExisting(logoUrl: "logo.webp", logoUrlDark: "logo-dark.webp");

        await _handler.Handle(
            new UpdatePlatformSettingsCommand("Renamed Console", "logo.webp", "logo-dark.webp", null, Guid.NewGuid()),
            CancellationToken.None);

        _imageStorageMock.Verify(
            s => s.DeleteImageAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Fact]
    public async Task Handle_UnchangedLogoResentAsComposedUrl_DeletesNothingAndStoresRawKey()
    {
        // The SPA resends the composed absolute URL it read (not the raw key)
        // when saving unrelated fields; that must not delete the live file,
        // and the stored value must be normalized back to the raw key.
        SetupExisting(logoUrl: "logo.webp");

        await _handler.Handle(
            new UpdatePlatformSettingsCommand(
                "Renamed Console", $"{PublicBaseUrl}/logo.webp", null, null, Guid.NewGuid()),
            CancellationToken.None);

        _imageStorageMock.Verify(
            s => s.DeleteImageAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never());
        _settingsRepoMock.Verify(
            r => r.UpdateAsync(
                It.Is<PlatformSettings>(s => s.LogoUrl == "logo.webp"),
                It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task Handle_LegacyComposedUrlRowReplaced_DeletesOldFileByKey()
    {
        // Rows written before key normalization hold the composed absolute URL;
        // replacing such a logo must still delete the old file (by its key).
        SetupExisting(logoUrl: $"{PublicBaseUrl}/old.webp");

        await _handler.Handle(
            new UpdatePlatformSettingsCommand("Auth Console", "new.webp", null, null, Guid.NewGuid()),
            CancellationToken.None);

        _imageStorageMock.Verify(
            s => s.DeleteImageAsync("old.webp", It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task Handle_ExternalLogoUrl_IsStoredUnchanged()
    {
        SetupExisting();

        await _handler.Handle(
            new UpdatePlatformSettingsCommand(
                "Auth Console", "https://cdn.example.org/brand/logo.png", null, null, Guid.NewGuid()),
            CancellationToken.None);

        _settingsRepoMock.Verify(
            r => r.UpdateAsync(
                It.Is<PlatformSettings>(s => s.LogoUrl == "https://cdn.example.org/brand/logo.png"),
                It.IsAny<CancellationToken>()),
            Times.Once());
    }

    [Fact]
    public async Task Handle_OldLightKeyMovedToDarkSlot_DeletesNothing()
    {
        SetupExisting(logoUrl: "logo.webp");

        await _handler.Handle(
            new UpdatePlatformSettingsCommand("Auth Console", null, "logo.webp", null, Guid.NewGuid()),
            CancellationToken.None);

        _imageStorageMock.Verify(
            s => s.DeleteImageAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }
}

public class UpdatePlatformSettingsCommandValidatorTests
{
    private readonly UpdatePlatformSettingsCommandValidator _validator = new();

    [Fact]
    public void EmptyPlatformName_IsRejected()
    {
        var result = _validator.Validate(new UpdatePlatformSettingsCommand("", null, null, null, Guid.NewGuid()));

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void PlatformNameTooLong_IsRejected()
    {
        var result = _validator.Validate(new UpdatePlatformSettingsCommand(new string('x', 201), null, null, null, Guid.NewGuid()));

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void LogoUrlDarkTooLong_IsRejected()
    {
        var result = _validator.Validate(new UpdatePlatformSettingsCommand("YourBrand Console", null, new string('x', 2049), null, Guid.NewGuid()));

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void FaviconUrlTooLong_IsRejected()
    {
        var result = _validator.Validate(new UpdatePlatformSettingsCommand("YourBrand Console", null, null, new string('x', 2049), Guid.NewGuid()));

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidRequest_Passes()
    {
        var result = _validator.Validate(new UpdatePlatformSettingsCommand("YourBrand Console", "logo.webp", "logo-dark.webp", null, Guid.NewGuid()));

        result.IsValid.Should().BeTrue();
    }
}


