using System.Collections;
using System.Globalization;
using System.Text.Json;
using Auth.Application.Configuration;
using Auth.Application.SystemSettings;

namespace Auth_API.Tests.Configuration;

/// <summary>
/// The registry's DefaultValue entries duplicate the settings-class defaults
/// (IConfiguration cannot see class defaults, so the console needs them to
/// display what actually runs). This guard fails when the two drift apart.
/// </summary>
public class SystemSettingsDefaultParityTests
{
    private static readonly Dictionary<string, object> SettingsInstances = new()
    {
        ["Jwt"] = new JwtSettings(),
        ["Password"] = new PasswordSettings(),
        ["Session"] = new SessionSettings(),
        ["TwoFactor"] = new TwoFactorSettings(),
        // S20 PR C: in the console from this change on, off and without an RP ID.
        ["Passkeys"] = new PasskeySettings(),
        // Array properties deliberately start empty (a non-empty initializer is an
        // unremovable prefix once the configuration binder appends to it), so the
        // EFFECTIVE default is what the production PostConfigure produces. Applying
        // it here keeps this guard pointed at the value a consumer really receives —
        // and at the value the console displays as the fallback.
        ["Gateway"] = Normalized(new GatewaySettings()),
        ["Email"] = new EmailSettings(),
        ["Notifications"] = new NotificationSettings(),
        ["AccountDeletion"] = new AccountDeletionSettings(),
        // The ExpiredDataCleanup section binds to this root. It went unguarded
        // until the retention window for pending registrations was added, so
        // its ten older defaults are checked here for the first time too.
        ["DataRetention"] = new DataRetentionSettings(),
        ["ImageStorage"] = Normalized(new ImageStorageSettings()),
        ["Registration"] = new RegistrationSettings(),
        // Unguarded until the self-service organization limit joined the switch.
        ["Organizations"] = new OrganizationSettings(),
        ["IdentityProvider"] = Normalized(new IdentityProviderSettings()),
        // ExternalAuth is omitted: its Google/Apple sub-objects default to
        // null (provider treats that as "not configured"), so nested class
        // defaults cannot be resolved by reflection.
        ["SecretManagement"] = new SecretManagementSettings(),
        // S13: the bot check ships Off, per surface, without keys.
        ["BotDefense"] = new BotDefenseSettings(),
        // S25 PR B: the sign-in comparison ships with no folder and 90-day windows.
        ["Risk"] = new RiskSettings()
    };

    private static GatewaySettings Normalized(GatewaySettings settings)
    {
        SettingsArrayNormalizer.Apply(settings);
        return settings;
    }

    private static ImageStorageSettings Normalized(ImageStorageSettings settings)
    {
        SettingsArrayNormalizer.Apply(settings);
        return settings;
    }

    private static IdentityProviderSettings Normalized(IdentityProviderSettings settings)
    {
        SettingsArrayNormalizer.Apply(settings);
        return settings;
    }

    /// <summary>
    /// The parity walk above skips a field the registry does not list, so it cannot
    /// notice that one of the refresh-cookie settings, or the list of phone apps'
    /// addresses (ADR 0010), went missing. These four are named: each must be registered with the default its class carries.
    /// </summary>
    [Theory]
    [InlineData("IdentityProvider", "SpaRefreshCookieEnabled", "True")]
    [InlineData("IdentityProvider", "FirstPartySpaOrigins", "")]
    [InlineData("IdentityProvider", "AppRedirectUris", "")]
    [InlineData("Jwt", "RefreshReplayGraceSeconds", "30")]
    public void RefreshCookieSettings_AreRegisteredWithTheirClassDefaults(
        string sectionKey, string fieldPath, string expected)
    {
        var section = SystemSettingsRegistry.Sections.Single(s => s.Key == sectionKey);
        var field = section.Fields.SingleOrDefault(f => f.Path == fieldPath);

        field.Should().NotBeNull($"{sectionKey}:{fieldPath} must be editable from the console");
        Normalize(field!.DefaultValue).Should().Be(expected);
        Normalize(ResolveProperty(SettingsInstances[section.ConfigRoot], fieldPath)).Should().Be(expected);
    }

    /// <summary>
    /// OI-78: each of these security values must be what a fresh database gets,
    /// because a database override never travels to a new database, so each must
    /// be the default in all three places that state one: the
    /// shipped appsettings.json, the settings class, and the registry the console
    /// displays as the fallback. The walk below compares only the last two, and
    /// skips ExternalAuth, so these are named.
    /// </summary>
    [Theory]
    [InlineData("Organizations", "AllowSelfServiceCreation", "False")]
    [InlineData("IdentityProvider", "SpaRefreshCookieEnabled", "True")]
    [InlineData("Email", "Enabled", "True")]
    // S08: ships off; an operator turns it on from the console once every
    // platform administrator has a second factor.
    [InlineData("TwoFactor", "EnforceForPlatformAdmins", "False")]
    // OI-101: an application's replay grace, 30 s everywhere.
    [InlineData("Jwt", "ApplicationRefreshReplayGraceSeconds", "30")]
    // S09: a new password that appears in a breach is refused by default.
    [InlineData("Password", "BreachedPasswordCheck:Enabled", "True")]
    // OI-145, D-145-1 (b): the accounts pages carry a handle, not the authorize URL.
    [InlineData("IdentityProvider", "AuthorizationRequestHandlesEnabled", "True")]
    [InlineData("IdentityProvider", "AuthorizationRequestLifetimeMinutes", "60")]
    // OI-155, D-155-3 (a): a sign-out in a browser ends every sign-in born there.
    [InlineData("IdentityProvider", "SingleLogoutEnabled", "True")]
    // OI-155 PR C, D-155-9: an application's sign-in ends with its SSO session.
    [InlineData("IdentityProvider", "ApplicationSessionsEndWithSsoSession", "True")]
    // OI-155 PR B2: back-channel logout is on; nothing is sent until an address is registered.
    [InlineData("IdentityProvider", "BackchannelLogoutEnabled", "True")]
    // S24: an emailed second-factor code lives ten minutes after each send.
    [InlineData("TwoFactor", "EmailCodeLifetimeMinutes", "10")]
    // OI-215: a deployment that changes nothing keeps a password and a name at sign-up.
    [InlineData("Registration", "PasswordAtSignUp", "True")]
    [InlineData("Registration", "NameAtSignUp", "True")]
    // D-110-2: twenty wrong codes per address in 24 hours.
    [InlineData("Email", "MaxWrongCodesPerDay", "20")]
    // S23: an application's two-step requirement ships in Monitor: it logs and refuses
    // nothing until an operator sets Enforce, which needs the sign-in journey of PR B.
    [InlineData("IdentityProvider", "ApplicationMfaEnforcement", "Monitor")]
    // ADR 0010: 7 days, for the phone apps an operator lists; the list ships empty.
    [InlineData("IdentityProvider", "AppSignInLifetimeHours", "168")]
    // S20 (PK19, PK2, N6): passkeys ship off and with no RP ID; a deployment turns them
    // on only once the RP ID is set, after the owner's steps. True here, or an RP ID, is
    // a passkey feature switched on for every new database.
    [InlineData("Passkeys", "Enabled", "False")]
    [InlineData("Passkeys", "RpId", "")]
    // OI-280 PR B, D-S20-21: a sign-in by code counts as the mailbox proof for five minutes when
    // the session adds a passkey.
    [InlineData("Passkeys", "CodeSignInProofMinutes", "5")]
    // S13: the bot check ships Off (no widget, no call) and, once on, fails per surface.
    [InlineData("BotDefense", "Mode", "Off")]
    [InlineData("BotDefense", "FailMode", "PerSurface")]
    [InlineData("BotDefense", "SiteKey", "")]
    [InlineData("BotDefense", "SiteverifyTimeoutMs", "2000")]
    // S25 PR B: no folder (no IP data) and 90-day windows, in all three places.
    // S25 PR C: ships Monitor; Notify only after the measurement's gate (ADR 0008).
    [InlineData("Risk", "Mode", "Monitor")]
    [InlineData("Risk", "DataDirectory", "")]
    [InlineData("Risk", "BaselineDays", "90")]
    [InlineData("Risk", "DormancyDays", "90")]
    public void ProductionDefaults_AgreeInFileClassAndRegistry(
        string configRoot, string fieldPath, string expected)
    {
        var section = SystemSettingsRegistry.Sections.Single(s => s.ConfigRoot == configRoot);
        var field = section.Fields.SingleOrDefault(f => f.Path == fieldPath);
        object instance = configRoot == ExternalAuthSettings.SectionName
            ? new ExternalAuthSettings()
            : SettingsInstances[configRoot];

        field.Should().NotBeNull($"{configRoot}:{fieldPath} must be editable from the console");
        Normalize(field!.DefaultValue).Should().Be(expected, "the registry default");
        Normalize(ResolveProperty(instance, fieldPath)).Should().Be(expected, "the settings-class default");
        ShippedFileValue("appsettings.json", configRoot, fieldPath).Should().Be(expected, "the appsettings.json value");
    }

    /// <summary>
    /// S25 (R-SET8, T-B1): the comparison's section holds exactly its four settings, in the
    /// Security group, all hot. The mode (PR C) offers exactly <c>Monitor</c> and <c>Notify</c>
    /// and ships <c>Monitor</c>. The folder is read-only in the console (a path anyone with
    /// the settings permission could change would make the server write files wherever its
    /// process can); the two windows are bounded to 30–365 in the registry and in the values
    /// read. Deliberate breaks: make the folder editable, change a bound, or ship
    /// <c>Notify</c> as the default; red.
    /// </summary>
    [Fact]
    public void RiskSection_HoldsItsFourSettings_TheModeMonitorFirst_TheFolderReadOnly_TheWindowsBounded()
    {
        var section = SystemSettingsRegistry.Sections.Single(s => s.Key == "Risk");

        section.Group.Should().Be(SettingGroups.Security);
        section.Fields.Select(f => f.Path).Should().Equal("Mode", "DataDirectory", "BaselineDays", "DormancyDays");
        section.Fields.Should().OnlyContain(f => !f.RestartRequired, "each is read per sign-in or per refresh");
        var mode = section.Fields.Single(f => f.Path == "Mode");
        mode.Kind.Should().Be(SettingKind.Enum);
        mode.AllowedValues.Should().Equal(Enum.GetNames<RiskMode>()).And.Equal("Monitor", "Notify");
        mode.DefaultValue.Should().Be(nameof(RiskMode.Monitor));
        new RiskSettings().ModeInForce.Should().Be(RiskMode.Monitor);
        section.Fields.Single(f => f.Path == "DataDirectory").Editable.Should().BeFalse();
        foreach (var window in section.Fields.Where(f => f.Path is "BaselineDays" or "DormancyDays"))
        {
            window.Kind.Should().Be(SettingKind.Int);
            window.Min.Should().Be(RiskSettings.MinDays).And.Be(30);
            window.Max.Should().Be(RiskSettings.MaxDays).And.Be(365);
        }
    }

    /// <summary>
    /// OI-332 T10: which forwarded client address the API believes is shown in the console, never saved
    /// there nor loaded from the database, read once at startup, and GatewayProof unless a settings file
    /// says Legacy. Deliberate break: make it editable, or default to Legacy; red.
    /// </summary>
    [Fact]
    public void ForwardedForTrust_IsReadOnly_RestartBound_AndGatewayProofByDefault()
    {
        var field = SystemSettingsRegistry.Sections.Single(s => s.Key == "Gateway")
            .Fields.Single(f => f.Path == nameof(GatewaySettings.ForwardedForTrust));

        field.Kind.Should().Be(SettingKind.Enum);
        field.AllowedValues.Should().Equal(Enum.GetNames<ForwardedForTrust>()).And.Equal("GatewayProof", "Legacy");
        field.DefaultValue.Should().Be(nameof(ForwardedForTrust.GatewayProof));
        field.ReadOnly.Should().BeTrue("the console never saves it");
        field.RestartRequired.Should().BeTrue("the API reads it once, at startup");
        new GatewaySettings().ForwardedForTrust.Should().Be(ForwardedForTrust.GatewayProof);
        Auth.Infrastructure.Configuration.DbSettingsConfigurationProvider.BuildOverrideData(
                [("Gateway", """{ "ForwardedForTrust": "Legacy" }""")], new Dictionary<string, int>())
            .Should().BeEmpty("a stored row never turns Legacy on");
    }

    /// <summary>
    /// The one place email stays off: local development, which has no mail server.
    /// Every other environment inherits the shipped ON (owner decision D-78-1).
    /// </summary>
    [Fact]
    public void EmailEnabled_StaysOffInDevelopment()
    {
        ShippedFileValue("appsettings.Development.json", "Email", "Enabled").Should().Be("False");
    }

    /// <summary>
    /// The window a sign-in stays recent enough to change two-factor
    /// authentication. Named rather than left to the walk below, which skips a
    /// field the registry does not list: it must be registered, hot, bounded to
    /// 5–60 and default to 15 in both places.
    /// </summary>
    [Fact]
    public void ReauthenticationWindow_IsRegisteredWithItsClassDefaultAndRange()
    {
        var section = SystemSettingsRegistry.Sections.Single(s => s.Key == "TwoFactor");
        var field = section.Fields.SingleOrDefault(f => f.Path == "ReauthenticationMaxAgeMinutes");

        field.Should().NotBeNull("TwoFactor:ReauthenticationMaxAgeMinutes must be editable from the console");
        Normalize(field!.DefaultValue).Should().Be("15");
        Normalize(ResolveProperty(SettingsInstances["TwoFactor"], "ReauthenticationMaxAgeMinutes")).Should().Be("15");
        field.Min.Should().Be(TwoFactorSettings.MinReauthenticationMaxAgeMinutes).And.Be(5);
        field.Max.Should().Be(TwoFactorSettings.MaxReauthenticationMaxAgeMinutes).And.Be(60);
        field.RestartRequired.Should().BeFalse("the guard reads it per request");
    }

    /// <summary>
    /// OI-280 PR B (D-S20-21): how long a sign-in by code counts as the mailbox proof when the
    /// session adds a passkey. Registered, hot, bounded to 1–15 in the registry the console edits and
    /// in the value the gate reads, whatever the configuration says, and 5 in both places.
    /// </summary>
    [Fact]
    public void CodeSignInProofTime_IsRegisteredWithItsClassDefaultAndRange()
    {
        var section = SystemSettingsRegistry.Sections.Single(s => s.Key == "Passkeys");
        var field = section.Fields.SingleOrDefault(f => f.Path == "CodeSignInProofMinutes");

        field.Should().NotBeNull("Passkeys:CodeSignInProofMinutes must be editable from the console");
        field!.Kind.Should().Be(SettingKind.Int);
        Normalize(field.DefaultValue).Should().Be("5");
        Normalize(ResolveProperty(SettingsInstances["Passkeys"], "CodeSignInProofMinutes")).Should().Be("5");
        field.Min.Should().Be(PasskeySettings.MinCodeSignInProofMinutes).And.Be(1);
        field.Max.Should().Be(PasskeySettings.MaxCodeSignInProofMinutes).And.Be(15);
        field.RestartRequired.Should().BeFalse("the gate reads it per request");

        new PasskeySettings { CodeSignInProofMinutes = 0 }.CodeSignInProof.Should().Be(TimeSpan.FromMinutes(1));
        new PasskeySettings { CodeSignInProofMinutes = 99 }.CodeSignInProof.Should().Be(TimeSpan.FromMinutes(15));
        new PasskeySettings().CodeSignInProof.Should().Be(TimeSpan.FromMinutes(5));
    }

    /// <summary>
    /// OI-101: the application replay grace window. 0 turns it off and 60 is the
    /// ceiling, in the registry the console edits and in the window the handler
    /// reads, whatever the configuration file says. Hot: the refresh handler reads
    /// it per request.
    /// </summary>
    [Fact]
    public void ApplicationReplayGrace_IsRegisteredFromZeroToSixty_AndTheHandlerNeverReadsMore()
    {
        var section = SystemSettingsRegistry.Sections.Single(s => s.Key == "Jwt");
        // S12: the signing key's name is its thumbprint, never a setting; Jwt:KeyId is read from
        // the settings file alone, for the key a deployment never rotated.
        SystemSettingsRegistry.TryGetField(section, "KeyId").Should().BeNull();
        var field = section.Fields.SingleOrDefault(f => f.Path == "ApplicationRefreshReplayGraceSeconds");

        field.Should().NotBeNull("Jwt:ApplicationRefreshReplayGraceSeconds must be editable from the console");
        field!.Kind.Should().Be(SettingKind.Int);
        field.Min.Should().Be(0);
        field.Max.Should().Be(JwtSettings.MaxApplicationRefreshReplayGraceSeconds).And.Be(60);
        field.RestartRequired.Should().BeFalse("the refresh handler reads it per request");

        new JwtSettings { ApplicationRefreshReplayGraceSeconds = 3600 }.ApplicationRefreshReplayGrace
            .Should().Be(TimeSpan.FromSeconds(60));
        new JwtSettings { ApplicationRefreshReplayGraceSeconds = -5 }.ApplicationRefreshReplayGrace
            .Should().Be(TimeSpan.Zero);
        new JwtSettings().ApplicationRefreshReplayGrace.Should().Be(TimeSpan.FromSeconds(30));
    }

    /// <summary>
    /// The two-factor card holds exactly these settings (OI-47). Refusing a reused
    /// authenticator-app code and asking a first factor for the emailed code while
    /// email is on have no setting: a rollout switch for either, once removed, must
    /// not come back through the registry, where a saved value could turn the
    /// protection off again.
    /// </summary>
    [Fact]
    public void TwoFactorSection_HoldsNoSwitchThatTurnsAProtectionOff()
    {
        var section = SystemSettingsRegistry.Sections.Single(s => s.Key == "TwoFactor");

        section.Fields.Select(f => f.Path).Should().BeEquivalentTo(
            ["ReauthenticationMaxAgeMinutes", "EnforceForPlatformAdmins", "EmailCodeLifetimeMinutes"]);
        typeof(TwoFactorSettings).GetProperties().Select(property => property.Name).Should().NotContain(
            ["RejectReusedCodes", "RequireEmailCodeForFirstFactor"],
            "a configuration file or an environment variable must have nothing to bind either switch to");
    }

    /// <summary>
    /// The external sign-in card holds exactly these settings (S10). The browser-bound nonce
    /// is always checked: a switch for it, once removed, must not come back through the
    /// registry, where a saved value could turn the protection off for every account.
    /// </summary>
    [Fact]
    public void ExternalAuthSection_HoldsNoNonceSwitch()
    {
        var section = SystemSettingsRegistry.Sections.Single(s => s.Key == "ExternalAuth");

        section.Fields.Select(f => f.Path).Should().BeEquivalentTo(
        [
            "Google:Enabled", "Google:ClientId", "Google:ClientSecret",
            "Apple:Enabled", "Apple:ServicesId", "Apple:TeamId", "Apple:KeyId", "Apple:PrivateKeyPem",
            "AvatarImport:Enabled", "AvatarImport:TimeoutMs", "AvatarImport:MaxBytes",
        ]);
        typeof(ExternalAuthSettings).GetProperties().Select(property => property.Name).Should().NotContain(
            "RequireNonce",
            "a configuration file or an environment variable must have nothing to bind the switch to");
    }

    /// <summary>
    /// The parity walk below skips, in silence, every section whose ConfigRoot has
    /// no entry in <see cref="SettingsInstances"/> — so the one protection a
    /// security default has against drifting from its class is a dictionary line
    /// that nothing obliges anyone to write. These roots carry security switches
    /// whose shipped default must be the one that runs; each must be walked.
    /// </summary>
    [Fact]
    public void RequiredConfigRoots_AreCovered()
    {
        string[] required = ["TwoFactor"];

        foreach (var root in required)
        {
            SystemSettingsRegistry.Sections.Should().Contain(
                section => section.ConfigRoot == root,
                $"{root} must be a section the console can show");
            SettingsInstances.Should().ContainKey(root,
                $"without an instance of its settings class, the parity walk skips {root} and its defaults are unguarded");
        }
    }

    [Fact]
    public void RegistryDefaults_MatchSettingsClassDefaults()
    {
        foreach (var section in SystemSettingsRegistry.Sections)
        {
            // Keyed by ConfigRoot, not Key: several console sections can
            // present one appsettings section (e.g. the AccountDeletion root).
            if (!SettingsInstances.TryGetValue(section.ConfigRoot, out var instance))
            {
                continue;
            }

            foreach (var field in section.Fields)
            {
                if (field.DefaultValue is null || field.Sensitive)
                {
                    continue;
                }

                var classDefault = ResolveProperty(instance, field.Path);

                Normalize(classDefault).Should().Be(
                    Normalize(field.DefaultValue),
                    $"registry default for {section.Key}:{field.Path} must mirror the settings-class default");
            }
        }
    }

    /// <summary>The value one shipped Auth_API settings file gives a key, or "&lt;absent&gt;".</summary>
    private static string ShippedFileValue(string fileName, string configRoot, string fieldPath)
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(SolutionDirectory(), "Auth_API", fileName)),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

        var current = document.RootElement;
        foreach (var segment in $"{configRoot}:{fieldPath}".Split(':'))
        {
            if (!current.TryGetProperty(segment, out current))
            {
                return "<absent>";
            }
        }

        return current.ValueKind switch
        {
            JsonValueKind.True => "True",
            JsonValueKind.False => "False",
            _ => current.ToString()
        };
    }

    private static string SolutionDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Auth.sln")))
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull("the tests must run from inside the solution tree");
        return directory!.FullName;
    }

    private static object? ResolveProperty(object instance, string path)
    {
        object? current = instance;
        foreach (var segment in path.Split(':'))
        {
            current = current?.GetType().GetProperty(segment)?.GetValue(current);
        }

        return current;
    }

    private static string Normalize(object? value) => value switch
    {
        null => "<null>",
        string text => text,
        IEnumerable enumerable => string.Join("|", enumerable.Cast<object>()),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "<null>"
    };
}
