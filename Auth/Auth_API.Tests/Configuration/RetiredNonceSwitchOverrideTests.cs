using Auth.Application.Configuration;
using Auth.Application.Features.SystemSettings.GetSystemSettings;
using Auth.Application.Features.SystemSettings.UpdateSystemSettings;
using Auth.Application.Interfaces;
using Auth.Application.SystemSettings;
using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using Auth.Infrastructure.Configuration;
using Auth_API.Tests.Administration;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.Configuration;

/// <summary>
/// S10 removed the switch that turned the external sign-in nonce check off. A deployment
/// that saved the external sign-in card while it existed still holds an ExternalAuth
/// override row naming it. That row must be inert (the switch does not come back from it)
/// and must heal itself: the card still reads and saves, and the next save drops the key.
/// Mirrors <see cref="RetiredTwoFactorSwitchOverrideTests"/>.
/// </summary>
public class RetiredNonceSwitchOverrideTests
{
    private const string StoredRow = """{"RequireNonce":false,"AvatarImport":{"TimeoutMs":4000}}""";

    private const string RetiredKey = "RequireNonce";

    private static readonly string[] CardFields =
    [
        "Google:Enabled", "Google:ClientId", "Google:ClientSecret",
        "Apple:Enabled", "Apple:ServicesId", "Apple:TeamId", "Apple:KeyId", "Apple:PrivateKeyPem",
        "AvatarImport:Enabled", "AvatarImport:TimeoutMs", "AvatarImport:MaxBytes",
    ];

    private static DbSettingsConfigurationProvider LoadedProvider()
    {
        var provider = new DbSettingsConfigurationProvider(() => [("ExternalAuth", StoredRow)], new Dictionary<string, int>());
        provider.Load();
        return provider;
    }

    [Fact]
    public void TheDatabaseProvider_LoadsTheRowsLiveKey_AndNotTheRetiredSwitch()
    {
        var provider = LoadedProvider();

        provider.LastLoadFailed.Should().BeFalse();
        provider.TryGet("ExternalAuth:AvatarImport:TimeoutMs", out var live).Should().BeTrue();
        live.Should().Be("4000", "the row's live field still applies");
        provider.TryGet($"ExternalAuth:{RetiredKey}", out _).Should()
            .BeFalse("RequireNonce is no longer a setting, so the stored false is never loaded");
    }

    [Fact]
    public async Task TheCardRead_ShowsNoFieldForTheRetiredSwitch()
    {
        var repository = new Mock<ISystemSettingsRepository>();
        repository
            .Setup(r => r.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([SystemSettingsTestSupport.ExistingRow("ExternalAuth", StoredRow)]);
        var users = new Mock<IUserRepository>();
        users
            .Setup(r => r.GetByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<User>());
        var configuration = new ConfigurationBuilder().Add(new ProviderSource(LoadedProvider())).Build();

        var result = await new GetSystemSettingsQueryHandler(
                repository.Object, users.Object, configuration, SystemSettingsTestSupport.SnapshotOf(configuration),
                new Mock<ISystemSettingsReloader>().Object)
            .Handle(new GetSystemSettingsQuery(), CancellationToken.None);

        result.IsError.Should().BeFalse();
        var card = result.Value.Sections.Single(s => s.Key == "ExternalAuth");
        card.Fields.Select(f => f.Path).Should().BeEquivalentTo(CardFields);
        card.Fields.Single(f => f.Path == "AvatarImport:TimeoutMs").OverrideValue.Should().Be(4000L);
    }

    [Fact]
    public async Task SavingTheCardWithWhatItShows_Succeeds_AndTheStoredRowLosesTheRetiredKey()
    {
        var rowVersion = new byte[] { 9, 9, 9, 9, 9, 9, 9, 9 };
        var repository = new Mock<ISystemSettingsRepository>();
        repository
            .Setup(r => r.GetAsync("ExternalAuth", It.IsAny<CancellationToken>()))
            .ReturnsAsync(SystemSettingsTestSupport.ExistingRow("ExternalAuth", StoredRow, rowVersion));
        repository
            .Setup(r => r.UpsertAsync(It.IsAny<SystemSettingsOverride>(), It.IsAny<byte[]?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SystemSettingsUpsertResult(true, [1, 1, 1, 1, 1, 1, 1, 1], 2));
        var users = new Mock<IUserRepository>();
        users
            .Setup(r => r.GetByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<User>());
        var configuration = new ConfigurationBuilder().Add(new ProviderSource(LoadedProvider())).Build();
        var handler = new UpdateSystemSettingsCommandHandler(
            repository.Object,
            users.Object,
            configuration,
            SystemSettingsTestSupport.SnapshotOf(configuration),
            new Mock<ISystemSettingsReloader>().Object,
            new Mock<IPublisher>().Object,
            new Mock<IIdpSessionIdleLimitChange>().Object,
            new Mock<IPasskeyRpIdChange>().Object,
            new Mock<ILogger<UpdateSystemSettingsCommandHandler>>().Object);

        // The console sends the card's own fields: the read above shows no other.
        var result = await handler.Handle(
            new UpdateSystemSettingsCommand(
                "ExternalAuth",
                SystemSettingsTestSupport.Json("""{"AvatarImport":{"TimeoutMs":4000}}"""),
                Convert.ToBase64String(rowVersion),
                Guid.NewGuid()),
            CancellationToken.None);

        result.IsError.Should().BeFalse("the card must stay saveable on a deployment that stored the old switch");
        repository.Verify(
            r => r.UpsertAsync(
                It.Is<SystemSettingsOverride>(o => o.SectionKey == "ExternalAuth"
                    && o.OverridesJson.Contains("4000")
                    && !o.OverridesJson.Contains(RetiredKey)),
                It.IsAny<byte[]?>(),
                It.IsAny<CancellationToken>()),
            Times.Once(),
            "the save replaces the whole row, so the retired key is gone from it");
    }

    // Adds an already-loaded provider to a configuration builder as it is.
    private sealed class ProviderSource(IConfigurationProvider provider) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => provider;
    }
}
