using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using System.Threading.RateLimiting;
using Asp.Versioning;
using Auth.Domain.Entities;
using Auth_API.Authorization;
using Auth_API.Common;
using Auth_API.Common.Authentication;
using Auth_API.Common.Errors;
using Auth_API.Common.FirstParty;
using Auth_API.Common.Filters;
using Auth_API.Common.HealthChecks;
using Auth_API.Common.Middleware;
using Auth_API.Common.Passkeys;
using Auth_API.Common.RateLimiting;
using Auth_API.Modules.Media.Filters;
using Auth_API.Tools;
using Auth.Application.Interfaces;
using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.Common.BotDefense;
using Auth.Application.Security;
using Auth.Application.SystemSettings;
using Auth.Domain.Interfaces.Repositories;
using Auth.Infrastructure;
using Auth.Infrastructure.Authentication;
using Auth.Infrastructure.Authentication.Passkeys;
using Auth.Infrastructure.Authorization;
using Auth.Infrastructure.BotDefense;
using Auth.Infrastructure.Persistence;
using Auth.Infrastructure.Services;
using Auth_API.Common.Logging;
using Auth_API.Modules.Media;
using Auth.Infrastructure.Notifications;
using Auth.Infrastructure.Notifications.Channels;
using Auth.Infrastructure.Notifications.Outbox;
using Microsoft.Extensions.FileProviders;
using Auth.Infrastructure.Configuration;
using Auth.Infrastructure.PrivacyPolicy;
using Auth.Infrastructure.Security;
using Auth.Shared.Configuration;
using Auth.Shared.Diagnostics;
using Auth.Shared.Http;
using Auth.Shared.Http.ErrorContract;
using Auth.Shared.RateLimiting;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Passkeys.Common;
using Auth.Application.Features.PrivacyPolicy.Common;
using Auth.Application.Validators;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Auth_Localization.Extensions;
using Serilog;
using Serilog.Events;
using Auth.Application.Security.Keyring;

// Prevent JWT claim type mapping (e.g., "sub" -> ClaimTypes.NameIdentifier)
// This ensures we can access claims by their original JWT names
JwtSecurityTokenHandler.DefaultInboundClaimTypeMap.Clear();

var builder = WebApplication.CreateBuilder(args);

// Machine-local overrides and generated secrets live in appsettings.{Environment}.local.json,
// which is git-ignored. The committed appsettings.{Environment}.json beside it carries only
// non-secret defaults. See LocalConfigurationExtensions for why the order matters.
builder.Configuration.AddEnvironmentLocalJsonFile(builder.Environment.EnvironmentName);

// Configure Serilog. Minimum levels route through LoggingLevelSwitchRegistry
// so they stay hot (system-settings saves apply immediately); sinks and
// enrichers stay file-owned and are built once here. A bootstrap logger is
// deliberately NOT used: the temp BuildServiceProvider below would freeze it
// before the real host build and abort startup.
var loggingLevelSwitches = new Auth_API.Common.Logging.LoggingLevelSwitchRegistry();
loggingLevelSwitches.ApplyFrom(builder.Configuration);

var serilogConfiguration = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration)
    // S13 (REVIEW-FIXES 167 F11): the bot check's verdicts also go to a file only the recorder
    // writes, the one the owner's gate counter reads; in code, after the file's sinks, so no
    // deployment's Serilog section can drop it.
    .WriteBotVerdictFile()
    .Enrich.FromLogContext()
    // Declared AFTER ReadFrom.Configuration so the switches win control of
    // the default level and the known override namespaces.
    .MinimumLevel.ControlledBy(loggingLevelSwitches.Default);

foreach (var (overrideNamespace, levelSwitch) in loggingLevelSwitches.Overrides)
{
    serilogConfiguration.MinimumLevel.Override(overrideNamespace, levelSwitch);
}

Log.Logger = serilogConfiguration.CreateLogger();

builder.Host.UseSerilog();

// Configuration
builder.Services.Configure<JwtSettings>(builder.Configuration.GetSection(JwtSettings.SectionName));
builder.Services.Configure<PasswordSettings>(builder.Configuration.GetSection(PasswordSettings.SectionName));
// The lock settings are bound from files with no validation, so a value outside
// what the lock rules can hold is clamped here, on every rebind (X12, LK1.6).
builder.Services.PostConfigure<PasswordSettings>(PasswordSettingsNormalizer.Apply);
builder.Services.Configure<GatewaySettings>(builder.Configuration.GetSection(GatewaySettings.SectionName));
// Array settings need a post-bind pass: the binder APPENDS configured entries to a
// non-empty property initializer (making the initializer unremovable), and the
// database settings layer masks entries removed in the console with empty-string
// tombstones. Both would otherwise keep a removed entry alive at runtime while the
// console reports it gone. Runs on every rebind, so it also holds after a save.
builder.Services.PostConfigure<GatewaySettings>(SettingsArrayNormalizer.Apply);
builder.Services.Configure<SessionSettings>(builder.Configuration.GetSection(SessionSettings.SectionName));
builder.Services.Configure<TwoFactorSettings>(builder.Configuration.GetSection(TwoFactorSettings.SectionName));
builder.Services.Configure<RegistrationSettings>(builder.Configuration.GetSection(RegistrationSettings.SectionName));
builder.Services.Configure<OrganizationSettings>(builder.Configuration.GetSection(OrganizationSettings.SectionName));
builder.Services.Configure<IdentityProviderSettings>(builder.Configuration.GetSection(IdentityProviderSettings.SectionName));
builder.Services.PostConfigure<IdentityProviderSettings>(SettingsArrayNormalizer.Apply);
// The IdP session cookie never takes the rate-limit identity cookie's name, in any case (OI-326 PR D,
// review of #231): the two would overwrite each other and no sign-in would last. The console refuses the
// name at save; this refuses it from a file.
builder.Services.AddOptions<IdentityProviderSettings>()
    .Validate(
        settings => !IdentityProviderSettings.IsRateLimitIdentityCookieName(settings.IdpSessionCookieName),
        $"IdentityProvider:IdpSessionCookieName must not be '{IdentityProviderSettings.RateLimitIdentityCookieName}' in any case: that is the rate-limit identity cookie's name.")
    .ValidateOnStart();
// S20: passkeys. Enabled is read per request, the RP ID once, at start-up (restart required),
// after the database settings layer joined: both are in the console's Passkeys section too.
builder.Services.Configure<PasskeySettings>(builder.Configuration.GetSection(PasskeySettings.SectionName));
// Password reset and email verification links are built from FrontendBaseUrl. An
// empty value silently yields a relative URL, i.e. a dead link in every email, so
// it is validated up front - but only when email is actually enabled. It is on in
// the base file and off in Development, so outside Development the placeholder
// FrontendBaseUrl stops the boot until a real one is set.
builder.Services.AddOptions<EmailSettings>()
    .Bind(builder.Configuration.GetSection(EmailSettings.SectionName))
    .Validate(
        settings => !settings.Enabled || Uri.IsWellFormedUriString(settings.FrontendBaseUrl, UriKind.Absolute),
        "Email:FrontendBaseUrl must be an absolute URL when Email:Enabled is true.")
    .ValidateOnStart();
builder.Services.Configure<NotificationSettings>(builder.Configuration.GetSection(NotificationSettings.SectionName));
builder.Services.Configure<GeoIpSettings>(builder.Configuration.GetSection(GeoIpSettings.SectionName));
// S25: read per sign-in and per refresh (IOptionsMonitor), so every value is hot.
builder.Services.Configure<RiskSettings>(builder.Configuration.GetSection(RiskSettings.SectionName));
builder.Services.Configure<ExternalAuthSettings>(builder.Configuration.GetSection(ExternalAuthSettings.SectionName));
// S13: the bot check. Every field is read per request (IOptionsMonitor), so the console's
// changes apply without a restart; the secret reaches configuration from the encrypted secrets
// file at startup (BotDefense:TurnstileSecret).
builder.Services.Configure<BotDefenseSettings>(builder.Configuration.GetSection(BotDefenseSettings.SectionName));
builder.Services.Configure<AccountDeletionSettings>(builder.Configuration.GetSection(AccountDeletionSettings.SectionName));
builder.Services.Configure<DataRetentionSettings>(builder.Configuration.GetSection(DataRetentionSettings.SectionName));
builder.Services.Configure<DataControllerSettings>(builder.Configuration.GetSection(DataControllerSettings.SectionName));
builder.Services.Configure<ImageStorageSettings>(builder.Configuration.GetSection(ImageStorageSettings.SectionName));
builder.Services.PostConfigure<ImageStorageSettings>(SettingsArrayNormalizer.Apply);
builder.Services.AddOptions<PrivacyPolicyPublicationSettings>()
    .Bind(builder.Configuration.GetSection(PrivacyPolicyPublicationSettings.SectionName))
    .Validate(
        settings => !string.IsNullOrWhiteSpace(settings.PhysicalPath),
        "PrivacyPolicyPublication:PhysicalPath must not be empty.")
    .ValidateOnStart();
// Scoped: it reads the image size limit through IOptionsSnapshot so a limit saved
// in the console governs the very next upload (see ImageUploadSizeLimitFilter).
builder.Services.AddScoped<ImageUploadSizeLimitFilter>();

// ════════════════════════════════════════════════════════════════════════════
// Secret Management - choose how the RSA signing key, HMAC key, and gateway token
// are stored and protected at rest (SecretManagement:StorageMode):
//   PlainText   -> stored directly in appsettings.Production.json (no encryption)
//   Certificate -> stored in an encrypted file; key ring protected by an X.509 certificate
//   Dpapi       -> stored in an encrypted file; key ring protected by Windows DPAPI (default)
// ════════════════════════════════════════════════════════════════════════════

// Load secret management settings from appsettings
var secretManagementSettings = builder.Configuration
    .GetSection(SecretManagementSettings.SectionName)
    .Get<SecretManagementSettings>() ?? new SecretManagementSettings();

var dpCertificateSettings = builder.Configuration
    .GetSection(DataProtectionCertificateSettings.SectionName)
    .Get<DataProtectionCertificateSettings>() ?? new DataProtectionCertificateSettings();

// Certificate is the shipped default so real deployments encrypt the key ring at rest, but a
// fresh clone has no certificate and would abort here. Development falls back to PlainText in
// that case; every other environment still fails fast. See ResolveStorageMode.
var configuredStorageMode = default(SecretStorageMode);
var storageMode = default(SecretStorageMode);
StartupStep.Run(
    "storage mode resolution",
    () =>
    {
        configuredStorageMode = AuthDataProtectionExtensions.ParseStorageMode(secretManagementSettings.StorageMode);
        storageMode = AuthDataProtectionExtensions.ResolveStorageMode(
            secretManagementSettings.StorageMode,
            builder.Environment.IsDevelopment(),
            dpCertificateSettings);
    });

// Generated plain-text secrets land in the running environment's own appsettings file unless
// one is configured explicitly, so a developer's keys never reach another environment's config.
var plainTextTargetFile = PlainTextSecretInitializer.ResolveTargetFile(
    secretManagementSettings.PlainTextTargetFile,
    builder.Environment.EnvironmentName);

// Data Protection key-ring location (encrypts the secrets file in Certificate/Dpapi modes).
// Defaults to %ProgramData%\AuthSystem\Keys; see AuthDataProtectionExtensions.ResolveKeyRingPath
// for why %LOCALAPPDATA% is unsafe under a service / IIS app-pool identity.
var dataProtectionKeyPath = AuthDataProtectionExtensions.ResolveKeyRingPath(
    builder.Configuration.GetValue<string>("DataProtection:KeyPath"));

// Fail fast if the crown-jewel secrets are sitting in plaintext in a Production
// config file. Runs BEFORE the DPAPI provider injects the decrypted key below,
// so it inspects the appsettings/env value, not the decrypted one.
StartupStep.Run(
    "production plaintext-secret check",
    () => ProductionSecretGuard.EnsureNoPlaintextSecrets(
        builder.Configuration, builder.Environment.IsProduction()));

// The framework's own forwarded-headers switch would make X-Forwarded-For from any caller the
// connection's address, under every limit and every recorded address (OI-332). See ForwardedHeadersGuard.
StartupStep.Run(
    "forwarded-headers switch check",
    () => ForwardedHeadersGuard.EnsureFrameworkForwardingIsOff(builder.Configuration));

// The key ring the secrets file is encrypted under, registered for the host and built once more
// for the startup steps that read or write the secrets file before the host exists. Loading the
// certificate can fail, so this is a step of its own.
IDataProtectionBuilder ConfigureSecretKeyRing(IDataProtectionBuilder dataProtection) => dataProtection
    .SetApplicationName("AuthSystem")
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeyPath))
    .ConfigureKeyProtection(storageMode, dpCertificateSettings);

IDataProtectionProvider bootDataProtection = null!;
StartupStep.Run(
    "data protection key ring setup",
    () =>
    {
        ConfigureSecretKeyRing(builder.Services.AddDataProtection());

        var bootServices = new ServiceCollection();
        ConfigureSecretKeyRing(bootServices.AddDataProtection());
        bootDataProtection = bootServices.BuildServiceProvider().GetRequiredService<IDataProtectionProvider>();
    });

// X03: nothing is generated while the database still holds data written under the key it would
// replace. Every generation path below calls this before it writes anything; see
// KeyRegenerationGuard for what counts as such data and for the dated override.
// The pepper step below writes into the same store after these paths: when it is going to mint a
// pepper, every check includes it, so a refusal there can never follow a write here.
bool PepperIsMissing() =>
    builder.Configuration.GetValue<bool>("Password:Pepper:Enabled")
    && string.IsNullOrEmpty(builder.Configuration["Password:Pepper:CurrentKeyId"]);

void EnsureSafeToGenerate(IReadOnlyCollection<GeneratedSecret> secrets, string? connectionStringToCheck)
{
    var warning = KeyRegenerationGuard.EnsureSafeToGenerate(
        PepperIsMissing() ? secrets.Append(GeneratedSecret.PasswordPepper).Distinct().ToList() : secrets,
        connectionStringToCheck,
        builder.Environment.IsDevelopment(),
        Environment.GetEnvironmentVariable(KeyRegenerationGuard.OverrideVariable),
        DateOnly.FromDateTime(DateTime.UtcNow));

    if (warning != null)
    {
        Log.Warning("{KeyRegeneration}", warning);
    }
}

Log.Information("Secret storage mode: {Mode}", storageMode);

if (storageMode != configuredStorageMode)
{
    Log.Warning(
        "SecretManagement:StorageMode is '{Configured}' but no DataProtection:Certificate is configured. " +
        "Falling back to {Effective} because this is the Development environment: secrets will be stored as " +
        "PLAIN TEXT in '{TargetFile}'. Configure DataProtection:Certificate (PfxPath or Thumbprint) to run " +
        "certificate mode locally. Non-Development environments fail to start instead of falling back.",
        configuredStorageMode, storageMode, plainTextTargetFile);
}

if (storageMode == SecretStorageMode.PlainText)
{
    // Secrets live as plain text in an appsettings file. Generate any missing values on first run.
    StartupStep.Run(
        "plain-text secret generation",
        () =>
        {
            var plainTextResult = PlainTextSecretInitializer.EnsureSecrets(
                builder.Configuration,
                builder.Environment.ContentRootPath,
                secretManagementSettings.AutoGenerateKeys,
                plainTextTargetFile,
                beforeGenerate: secrets => EnsureSafeToGenerate(
                    secrets, builder.Configuration.GetConnectionString("AuthDb")));

            if (plainTextResult.Generated)
            {
                // Inject into the running configuration so this process uses the new values immediately.
                builder.Configuration.AddInMemoryCollection(plainTextResult.ConfigValues);

                Log.Information("Generated plain-text secrets: {Keys}", string.Join(", ", plainTextResult.GeneratedKeys));

                if (plainTextResult.PublicKeyPem != null)
                {
                    Log.Information("JWT Public Key (for external validation):\n{PublicKey}", plainTextResult.PublicKeyPem);
                }

                if (plainTextResult.PersistError != null)
                {
                    Log.Warning(
                        "Generated secrets are active for this run but were NOT saved to disk. They will be " +
                        "regenerated on restart (invalidating existing tokens) until this is fixed. {Error}",
                        plainTextResult.PersistError);
                }
            }
        });
}
else
{
    // Certificate / Dpapi: secrets are stored in an encrypted file, decrypted via the key ring.
    var dpapiProvider = bootDataProtection;

    // Add encrypted secrets to configuration (overrides appsettings.json values). A file the
    // application pool cannot open throws here, so it is a step.
    StartupStep.Run(
        "secrets file load",
        () => Auth.Infrastructure.Configuration.SecretConfigurationExtensions.AddDpapiSecrets(
            builder.Configuration, dpapiProvider, secretManagementSettings.SecretFilePath));

    // Auto-generate keys on FIRST startup ONLY (when the secrets file does not yet exist).
    // After first startup the file exists, so keys are loaded and never regenerated. A file
    // that is missing on a deployment that has run before looks exactly like a first start,
    // so the database is checked before the new file is written (X03).
    if (secretManagementSettings.AutoGenerateKeys && !File.Exists(secretManagementSettings.SecretFilePath))
    {
        StartupStep.Run(
            "first-start key generation",
            () =>
            {
                Log.Information("First startup detected - auto-generating cryptographic keys...");

                var secretService = new DpapiSecretService(
                    dpapiProvider,
                    Options.Create(secretManagementSettings),
                    new Microsoft.Extensions.Logging.Abstractions.NullLogger<DpapiSecretService>());

                var keyGenResult = secretService.GenerateMissingKeysAsync(
                        CancellationToken.None,
                        beforeSave: generated => EnsureSafeToGenerate(
                            KeyRegenerationGuard.GeneratedBy(generated),
                            builder.Configuration.GetConnectionString("AuthDb")))
                    .GetAwaiter().GetResult();

                if (keyGenResult.GeneratedKeys.Count == 0)
                {
                    // Every write waits for any other process's write (OI-217): one that started on
                    // the same missing file wrote it first, and this process generated nothing.
                    Log.Information(
                        "Another API process created the secrets file at {Path} after this one found it missing; " +
                        "this process loaded that file and generated nothing.",
                        secretManagementSettings.SecretFilePath);
                }
                else
                {
                    Log.Information("Generated keys: {Keys}", string.Join(", ", keyGenResult.GeneratedKeys));
                }

                if (keyGenResult.PublicKeyPem != null)
                {
                    Log.Information("JWT Public Key (for external validation):\n{PublicKey}", keyGenResult.PublicKeyPem);
                }

                // The service logs into a NullLogger here, so the line the operator must act on is written here.
                if (keyGenResult.IdentifierKeyGenerated)
                {
                    Log.Warning(
                        "Generated a new secrets file at {Path}. Back it up now, with the Data Protection key ring " +
                        "and certificate: the account-deletion identifier key in it is PERMANENT, and a lost file " +
                        "cannot be regenerated once the system is in use.",
                        secretManagementSettings.SecretFilePath);
                }

                // Rebuild configuration to pick up newly generated secrets
                Auth.Infrastructure.Configuration.SecretConfigurationExtensions.AddDpapiSecrets(
                    builder.Configuration, dpapiProvider, secretManagementSettings.SecretFilePath);
            });
    }
    else if (File.Exists(secretManagementSettings.SecretFilePath))
    {
        Log.Debug("Loading existing secrets from {Path}", secretManagementSettings.SecretFilePath);

        // Top up ONLY secrets introduced after this file was created.
        //
        // The first-startup gate above stays deliberately. A blanket top-up
        // here would re-mint whichever of the JWT / refresh / gateway secrets
        // happened to read empty — a restored pre-fix backup, a renamed
        // property, a changed SecretFilePath — invalidating every issued token,
        // or leaving the API Gateway holding a token this process no longer
        // accepts: a total outage that repeats on every restart, logged at
        // Information. This path therefore provisions the late-added permanent
        // identifier key, logs at Warning, and checks the deletion registry
        // BEFORE it writes (KeyRegenerationGuard, X03); and the gateway's
        // forwarding key below (OI-332); and nothing else.
        if (secretManagementSettings.AutoGenerateKeys
            && string.IsNullOrWhiteSpace(builder.Configuration["AccountDeletion:IdentifierHmacKeyPlain"]))
        {
            StartupStep.Run(
                "identifier-key top-up",
                () =>
                {
                    var topUpService = new DpapiSecretService(
                        dpapiProvider,
                        Options.Create(secretManagementSettings),
                        new Microsoft.Extensions.Logging.Abstractions.NullLogger<DpapiSecretService>());

                    // A file that does not decrypt (a rotated certificate, a missing key ring) also
                    // reads as "no identifier key". Reading it first stops here with the decryption
                    // error, instead of a generation check that blames a missing file.
                    topUpService.LoadSecretsAsync(CancellationToken.None).GetAwaiter().GetResult();

                    EnsureSafeToGenerate(
                        [GeneratedSecret.IdentifierKey], builder.Configuration.GetConnectionString("AuthDb"));

                    var mintedIdentifierKey = Auth.Shared.Configuration.KeyMaterialGenerator.GenerateHmacKeyBase64();

                    // Written only while the file still has no key: another API process may have
                    // provisioned one since this one loaded the file, and that key stays (OI-217).
                    var wroteIdentifierKey = topUpService
                        .ProvisionIdentifierKeyAsync(mintedIdentifierKey, CancellationToken.None).GetAwaiter().GetResult();

                    // Re-layer so this process uses the key the file holds.
                    Auth.Infrastructure.Configuration.SecretConfigurationExtensions.AddDpapiSecrets(
                        builder.Configuration, dpapiProvider, secretManagementSettings.SecretFilePath);

                    if (wroteIdentifierKey)
                    {
                        Log.Warning(
                            "Provisioned the missing account-deletion identifier HMAC key into the existing secrets " +
                            "file (fingerprint {Fingerprint}). This key is PERMANENT: back it up with the secrets file " +
                            "and never rotate it. If this message appears on a later restart, the secrets file is not " +
                            "persisting.",
                            KeyRegenerationGuard.Fingerprint(mintedIdentifierKey));
                    }
                    else
                    {
                        Log.Information(
                            "Another API process provisioned the account-deletion identifier HMAC key first; this process " +
                            "loaded it from the secrets file (fingerprint {Fingerprint}).",
                            KeyRegenerationGuard.Fingerprint(builder.Configuration["AccountDeletion:IdentifierHmacKeyPlain"]!));
                    }
                });
        }
    }

    // The gateway's forwarding key (OI-332), written into an existing file that has none: the one secret
    // topped up whatever AutoGenerateKeys says, since nothing stored derives from it. Beside the top-up
    // above, not inside its AutoGenerateKeys condition. See ForwardingKeyTopUp. The line names the key,
    // never its value.
    StartupStep.Run(
        "forwarding-key top-up",
        () =>
        {
            switch (ForwardingKeyTopUp.Run(builder.Configuration, dpapiProvider, secretManagementSettings))
            {
                case ForwardingKeyTopUp.Outcome.Written:
                    Log.Warning(
                        "Provisioned the missing API Gateway forwarding key ({Key}) into the existing secrets file at " +
                        "{Path}. Restart the API Gateway after this process: until it reads the same key it proves no " +
                        "client address, and every request it forwards is counted on its own address.",
                        ForwardedForProof.KeyConfigurationKey, secretManagementSettings.SecretFilePath);
                    break;
                case ForwardingKeyTopUp.Outcome.WrittenByAnotherProcess:
                    Log.Information(
                        "Another API process provisioned the API Gateway forwarding key first; this process loaded it from the secrets file.");
                    break;
            }
        });
}

// Every secret the process cannot serve a request without must exist NOW, not
// at the first request that happens to touch it. See RequiredSecretsGuard.
StartupStep.Run(
    "required-secrets check",
    () => RequiredSecretsGuard.EnsureAllPresent(builder.Configuration, storageMode.ToString()));

// The HMAC keyring every opaque credential's stored fingerprint is computed under
// (S11): loaded and validated here, once, before anything that hashes a credential
// is built. A key that is malformed, too short, or that disagrees with the single
// key stops the boot with the reason, instead of failing the first sign-in.
// Whenever secrets live in the encrypted file, the ring is taken from that file alone:
// a Keyring:Hmac value from any other source stops the boot here (S11 SEC-1).
// The same step proves the signing key can sign (a private part, at least 2048 bits) and the
// gateway token is long enough (X03), instead of the first sign-in finding out. It loads the
// signing keyring there, once (S12): the token service, every validator and the JWKS read the
// keys this step checked, and a keyring change swaps them in one place.
HmacKeyring? hmacKeyring = null;
SigningKeyRing? signingKeyRing = null;
StartupStep.Run(
    "key material validation",
    () =>
    {
        hmacKeyring = HmacKeyringConfiguration.Load(
            builder.Configuration, secretFileOnly: storageMode != SecretStorageMode.PlainText);
        signingKeyRing = KeyMaterialValidator.Validate(
            builder.Configuration, bootDataProtection, builder.Environment.IsDevelopment(),
            plainText: storageMode == SecretStorageMode.PlainText);

        // The first start that loads a staged signing key records when it was published: a
        // scheduled promote waits 24 hours from then (S12).
        var (recordedRing, publication, publicationError) = SigningKeyPublication.RecordAsync(
                new DpapiSecretService(
                    bootDataProtection,
                    Options.Create(secretManagementSettings),
                    new Microsoft.Extensions.Logging.Abstractions.NullLogger<DpapiSecretService>()),
                signingKeyRing,
                DateTime.UtcNow,
                CancellationToken.None)
            .GetAwaiter().GetResult();
        signingKeyRing = recordedRing;

        if (publication == SigningKeyPublication.Outcome.Failed)
        {
            Log.Warning(
                publicationError,
                "The staged signing key {Kid} is published, but the secrets file could not record when: a promote " +
                "stays refused until a later start records it. Restart the API once the secrets file can be written.",
                signingKeyRing.Ring.Next?.Kid);
        }
        else if (publication == SigningKeyPublication.Outcome.StagedKeyChanged)
        {
            Log.Warning(
                "The staged signing key {Kid} this process loaded is no longer staged in the secrets file: another " +
                "API process changed the keyring. Restart this process.",
                signingKeyRing.Ring.Next?.Kid);
        }

        // Until the first keyring change saves the ring, the one key keeps the name it has always
        // been published under. A database override of Jwt:KeyId is no longer read (S12), so this
        // line is what to compare with the JWKS saved before the deploy.
        if (signingKeyRing.Source.HoldsRing && !signingKeyRing.Ring.Persisted)
        {
            Log.Information(
                "Signing key {Kid} from {Source} is not yet in a saved keyring; it is published under that kid until the first keyring change.",
                signingKeyRing.Ring.Current.Kid, signingKeyRing.Source.Setting);
        }
    });
builder.Services.AddSingleton(new HmacKeyringHolder(hmacKeyring!));

// The process's signing keys (S12): one holder behind the material every validator reads and the
// ring the keyring commands change.
var signingKeys = new SigningKeyRingHolder(signingKeyRing!);
builder.Services.AddSingleton(signingKeys);
builder.Services.AddSingleton<ISigningKeyMaterial>(signingKeys);
builder.Services.AddSingleton<ISigningKeyRing>(signingKeys);

// The mode this process actually runs in, not the configured one (Development without a
// certificate falls back to PlainText): the keyring commands refuse on this one (S11).
builder.Services.AddSingleton(new ResolvedSecretStorageMode(
    storageMode.ToString(), storageMode == SecretStorageMode.PlainText));

// Register SecretManagementSettings
builder.Services.Configure<SecretManagementSettings>(
    builder.Configuration.GetSection(SecretManagementSettings.SectionName));

// Register DpapiSecretService
builder.Services.AddSingleton<IDpapiSecretService>(sp =>
    new DpapiSecretService(
        sp.GetRequiredService<IDataProtectionProvider>(),
        sp.GetRequiredService<IOptions<SecretManagementSettings>>(),
        sp.GetRequiredService<ILogger<DpapiSecretService>>()));

// ════════════════════════════════════════════════════════════════════════════

// Database
// The null-check cannot fire while appsettings.json ships a non-empty
// placeholder for this key, so the placeholder gets its own check.
string connectionString = null!;
StartupStep.Run(
    "connection-string resolution check",
    () =>
    {
        connectionString = builder.Configuration.GetConnectionString("AuthDb")
            ?? throw new InvalidOperationException("Connection string 'AuthDb' not found.");
        ConnectionStringGuard.EnsureResolved(connectionString);
    });

builder.Services.AddSingleton<IDbConnectionFactory>(_ => new SqlConnectionFactory(connectionString));

// Probes a candidate connection string before the admin API commits it to the
// secrets file. Stateless, so a singleton.
builder.Services.AddSingleton<IConnectionStringProbe, SqlConnectionStringProbe>();

// ════════════════════════════════════════════════════════════════════════════
// Dynamic system settings: a database-backed configuration layer over the
// file/env layers (secret-owned keys are filtered on both the read and the
// write path, so the secret provider stays authoritative for them). The
// provider fails open — database down means file values. Those must be bootable
// on their own: with Email:Enabled on in the base file, a FrontendBaseUrl kept
// only in the database leaves the file's placeholder, and the boot rule above
// stops the process.
// Escape hatch: AUTH_DISABLE_DB_SETTINGS=true skips the layer entirely so a
// bad override can always be bypassed and reset.
// ════════════════════════════════════════════════════════════════════════════
var disableDbSettings = string.Equals(
    Environment.GetEnvironmentVariable("AUTH_DISABLE_DB_SETTINGS"), "true", StringComparison.OrdinalIgnoreCase);

// Stamped into rate-limiter partition keys; bumps whenever a reload changed
// the loaded overrides so new partitions pick up new limits.
Func<int> settingsVersion = () => 0;

// Baseline snapshot BEFORE the database layer: what every field falls back
// to on reset (files/env). Captured here because files never change while
// the process runs.
var settingsBaseline = StartupValuesSnapshot.CaptureValues(builder.Configuration);

if (!disableDbSettings)
{
    var dbSettingsSource = new DbSettingsConfigurationSource(
        connectionString,
        DbSettingsConfigurationProvider.CaptureBaselineArrayLengths(builder.Configuration));
    ((IConfigurationBuilder)builder.Configuration).Add(dbSettingsSource);

    builder.Services.AddSingleton<ISystemSettingsReloader>(_ => dbSettingsSource.Provider!);
    builder.Services.AddHostedService<SystemSettingsRefreshService>();
    settingsVersion = () => dbSettingsSource.Provider?.Version ?? 0;
}
else
{
    Log.Warning("AUTH_DISABLE_DB_SETTINGS=true - database system-settings overrides are DISABLED for this run.");
    builder.Services.AddSingleton<ISystemSettingsReloader, NullSystemSettingsReloader>();
}

// The passkeys' RP ID, read once (PK2, restart required) and AFTER the database layer
// joined: an RP ID saved in the console takes effect at the next start, as the console
// says. Read before it, a saved value would never reach the passkeys, while the snapshot
// below showed it as the one this process started with (S20 PR C).
builder.Services.AddSingleton(PasskeyRpIdAtStartup.From(builder.Configuration));

// Startup snapshot AFTER the database layer: what this process actually
// booted with — the reference for "pending restart" badges.
builder.Services.AddSingleton<IStartupValuesSnapshot>(
    new StartupValuesSnapshot(settingsBaseline, StartupValuesSnapshot.CaptureValues(builder.Configuration)));

// Repositories
builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IUserEncryptionKeyRepository, UserEncryptionKeyRepository>();
builder.Services.AddScoped<IAccountDeletionRequestRepository, AccountDeletionRequestRepository>();
builder.Services.AddScoped<IAccountDeletionTombstoneRepository, AccountDeletionTombstoneRepository>();
builder.Services.AddScoped<IAccountDeletionVerificationRepository, AccountDeletionVerificationRepository>();
builder.Services.AddScoped<IPrivacyPolicyVersionRepository, PrivacyPolicyVersionRepository>();
builder.Services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
builder.Services.AddScoped<IRoleRepository, RoleRepository>();
builder.Services.AddScoped<IPermissionRepository, PermissionRepository>();
builder.Services.AddScoped<ILoginAttemptRepository, LoginAttemptRepository>();
builder.Services.AddScoped<IApiKeyRepository, ApiKeyRepository>();
// Machine credentials (OI-128): an application's machine keys, and the single-use record of
// the client assertions signed with them.
builder.Services.AddScoped<IApplicationMachineKeyRepository, ApplicationMachineKeyRepository>();
builder.Services.AddScoped<IClientAssertionJtiStore, ClientAssertionJtiStore>();
// Delegated access between applications (OI-293): which application is open to which actor.
builder.Services.AddScoped<IApplicationDelegationGrantRepository, ApplicationDelegationGrantRepository>();
builder.Services.AddScoped<IApplicationDefaultRoleGrantRepository, ApplicationDefaultRoleGrantRepository>();
// People's agreements that an application may act for them (OI-293 P5): authorize, the consent
// page and the token exchange read them.
builder.Services.AddScoped<IDelegationConsentRepository, DelegationConsentRepository>();
builder.Services.AddScoped<IAuditLogRepository, AuditLogRepository>();
builder.Services.AddScoped<IUploadedImageRepository, UploadedImageRepository>();
builder.Services.AddScoped<IPasswordHistoryRepository, PasswordHistoryRepository>();
builder.Services.AddScoped<IUserSessionRepository, UserSessionRepository>();
builder.Services.AddScoped<IUserUiPreferenceRepository, UserUiPreferenceRepository>();
builder.Services.AddScoped<IUserListViewRepository, UserListViewRepository>();
builder.Services.AddScoped<IUserKnownDeviceRepository, UserKnownDeviceRepository>();
// Singleton: the GeoLite2 reader memory-maps its file once and is thread-safe
// for reads, so opening it per request would only add I/O to the sign-in path.
builder.Services.AddSingleton<IGeoIpLookup, GeoIpLookup>();
// S25 PR B: the comparison of each platform sign-in with the account's history (AD5, AD10).
// The reads are scoped like every repository; the IP data is one in-memory pair per process,
// loaded and refreshed in the background (never on a sign-in, ARR-0804); the rules are pure.
builder.Services.AddScoped<ISignInRiskReadRepository, SignInRiskReadRepository>();
builder.Services.AddSingleton<Auth.Infrastructure.IpIntelligence.DbIpIntelligence>();
builder.Services.AddSingleton<IIpIntelligence>(sp => sp.GetRequiredService<Auth.Infrastructure.IpIntelligence.DbIpIntelligence>());
builder.Services.AddSingleton<Auth.Application.Features.Authentication.SignInRisk.IRiskSignalRule, Auth.Application.Features.Authentication.SignInRisk.NewDeviceRiskRule>();
builder.Services.AddSingleton<Auth.Application.Features.Authentication.SignInRisk.IRiskSignalRule, Auth.Application.Features.Authentication.SignInRisk.NewCountryRiskRule>();
builder.Services.AddSingleton<Auth.Application.Features.Authentication.SignInRisk.IRiskSignalRule, Auth.Application.Features.Authentication.SignInRisk.NewNetworkRiskRule>();
builder.Services.AddSingleton<Auth.Application.Features.Authentication.SignInRisk.IRiskSignalRule, Auth.Application.Features.Authentication.SignInRisk.AfterFailuresRiskRule>();
builder.Services.AddSingleton<Auth.Application.Features.Authentication.SignInRisk.IRiskSignalRule, Auth.Application.Features.Authentication.SignInRisk.DormantRiskRule>();
builder.Services.AddSingleton<Auth.Application.Features.Authentication.SignInRisk.ISignInRiskEvaluator, Auth.Application.Features.Authentication.SignInRisk.SignInRiskEvaluator>();
// The monthly download of DB-IP's two Lite files (AD13): a fixed host, one budget per file,
// one retry written by hand. No redirect is followed, no cookie kept, and the handler
// decompresses nothing: the client reads the gzip itself, so its size is bounded.
builder.Services.AddHttpClient<Auth.Infrastructure.IpIntelligence.IpDataDownloadClient>(client =>
{
    client.Timeout = Auth.Infrastructure.IpIntelligence.IpDataDownloadClient.Budget + TimeSpan.FromSeconds(5);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("AuthSystem-IpData/1.0");
})
// Held by a singleton (the refresher), so the factory never rotates its handler: a pooled
// connection lives at most two minutes instead, and the host is resolved again after that.
.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    AllowAutoRedirect = false,
    UseCookies = false,
    AutomaticDecompression = System.Net.DecompressionMethods.None,
    PooledConnectionLifetime = TimeSpan.FromMinutes(2)
})
// The address is fixed and public; the factory's own lines would only repeat it every cycle.
.RemoveAllLoggers();
builder.Services.AddSingleton<Auth.Infrastructure.IpIntelligence.IpDataRefresher>();
builder.Services.AddHostedService<Auth.Infrastructure.IpIntelligence.IpDataRefreshService>();
builder.Services.AddScoped<IApplicationRepository, ApplicationRepository>();
// The single authority on "may this user sign in to this application?", asked by
// the authorize, token-exchange and refresh paths alike.
builder.Services.AddScoped<IApplicationAccessRepository, ApplicationAccessRepository>();
builder.Services.AddScoped<IPasswordResetTokenRepository, PasswordResetTokenRepository>();
builder.Services.AddScoped<IAuthorizationCodeRepository, AuthorizationCodeRepository>();
// Pending authorize requests behind the accounts pages' handle (OI-145).
builder.Services.AddScoped<IAuthorizationRequestRepository, AuthorizationRequestRepository>();
builder.Services.AddScoped<IIdpSessionRepository, IdpSessionRepository>();
builder.Services.AddScoped<IRevokedTokenStore, RevokedTokenStore>();
builder.Services.AddScoped<ITwoFactorChallengeRepository, TwoFactorChallengeRepository>();
// Second-factor sign-in state: attempt reservations and the login commit, each a
// conditional statement (or one transaction of them) rather than a whole-row write.
builder.Services.AddScoped<ITwoFactorStateStore, TwoFactorStateStore>();
// The codes emailed before an account binds its first second factor.
builder.Services.AddScoped<ITwoFactorBindCodeRepository, TwoFactorBindCodeRepository>();
// S20: the passkeys, their ceremony challenges, and whether the database holds their schema
// (asked once; every passkey read answers "none" without it). The WebAuthn library sits
// behind IWebAuthnVerifier and is built per call, only while passkeys run.
builder.Services.AddSingleton<IPasskeySchema, PasskeySchemaProbe>();
builder.Services.AddScoped<IUserPasskeyRepository, UserPasskeyRepository>();
builder.Services.AddScoped<IWebAuthnChallengeRepository, WebAuthnChallengeRepository>();
builder.Services.AddScoped<IWebAuthnVerifier, Fido2WebAuthnVerifier>();
builder.Services.AddScoped<PasskeyFeature>();
builder.Services.AddScoped<PasskeyRegistrationGate>();
builder.Services.AddScoped<RecentPasskeyRevocation>();
// S20 PR B: the steps every passkey sign-in shares (the sign-in and the deletion recovery);
// the second factors an account can use right now, which mask the passkey while passkeys do
// not run (D-150-4); and the refusal of a passkey-only administrator at every other door
// (D-S20-4 (ii-s)).
builder.Services.AddScoped<PasskeyAssertionCeremony>();
builder.Services.AddScoped<UsableSecondFactors>();
builder.Services.AddScoped<PasskeyOnlyAdministratorRule>();
builder.Services.AddScoped<IEmailVerificationTokenRepository, EmailVerificationTokenRepository>();
builder.Services.AddScoped<IPendingRegistrationRepository, PendingRegistrationRepository>();
builder.Services.AddScoped<IOrganizationRepository, OrganizationRepository>();
builder.Services.AddScoped<IOwnershipTransferCodeRepository, OwnershipTransferCodeRepository>();
builder.Services.AddScoped<IExternalAuthProviderRepository, ExternalAuthProviderRepository>();
builder.Services.AddScoped<IUserExternalLoginRepository, UserExternalLoginRepository>();
builder.Services.AddScoped<IWebhookKeyRepository, WebhookKeyRepository>();
builder.Services.AddScoped<IDashboardStatsRepository, DashboardStatsRepository>();
builder.Services.AddScoped<ISecretOperationChallengeRepository, SecretOperationChallengeRepository>();
builder.Services.AddScoped<ISecretRotationImpactRepository, SecretRotationImpactRepository>();
builder.Services.AddScoped<IPlatformSettingsRepository, PlatformSettingsRepository>();
builder.Services.AddScoped<ISystemSettingsRepository, SystemSettingsRepository>();
builder.Services.AddScoped<INotificationTypeRepository, NotificationTypeRepository>();
builder.Services.AddScoped<INotificationTemplateRepository, NotificationTemplateRepository>();
builder.Services.AddScoped<INotificationLayoutRepository, NotificationLayoutRepository>();
builder.Services.AddScoped<ILoginDesignRepository, LoginDesignRepository>();
builder.Services.AddScoped<INotificationOutboxRepository, NotificationOutboxRepository>();

// Domain Event Dispatcher
builder.Services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();

// ════════════════════════════════════════════════════════════════════════════
// Password pepper (Argon2id KnownSecret): ensure material exists when peppering is enabled.
// The pepper is required-when-enabled and safe to create on demand (it never invalidates tokens),
// so it is provisioned here independently of AutoGenerateKeys, covering fresh AND existing
// deployments. Running with an ephemeral pepper would lock out users on restart, so persistence
// failure is fatal. "Safe to create" holds only while no stored hash was peppered under a pepper
// this process cannot see, so the database is checked before anything is written (X03).
// ════════════════════════════════════════════════════════════════════════════
if (PepperIsMissing())
{
    StartupStep.Run(
        "password pepper provisioning",
        () =>
        {
            EnsureSafeToGenerate([GeneratedSecret.PasswordPepper], connectionString);

            var pepperValue = Auth.Shared.Configuration.KeyMaterialGenerator.GeneratePepperBase64();
            var pepperConfig = new Dictionary<string, string?>
            {
                ["Password:Pepper:Keys:1"] = pepperValue,
                ["Password:Pepper:CurrentKeyId"] = "1"
            };

            if (storageMode == SecretStorageMode.PlainText)
            {
                var pepperPersistError = Auth.Shared.Configuration.PlainTextSecretInitializer.Persist(
                    builder.Environment.ContentRootPath,
                    plainTextTargetFile,
                    pepperConfig);

                if (pepperPersistError != null)
                {
                    throw new InvalidOperationException(
                        $"Password peppering is enabled but the generated pepper could not be persisted: {pepperPersistError}. " +
                        "Refusing to start with an ephemeral pepper (it would lock out all users on restart).");
                }

                builder.Configuration.AddInMemoryCollection(pepperConfig);
                Log.Information("Generated and persisted Argon2id password pepper (peppering enabled).");
            }
            else
            {
                // Certificate / Dpapi: persist into the encrypted secret file using the same key ring.
                var pepperSecretService = new DpapiSecretService(
                    bootDataProtection,
                    Options.Create(secretManagementSettings),
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<DpapiSecretService>.Instance);

                // Written only while the file still names no pepper: another API process may have
                // provisioned one since this one loaded the file, and that pepper stays (OI-217).
                var wrotePepper = pepperSecretService
                    .ProvisionPasswordPepperAsync(pepperValue, CancellationToken.None).GetAwaiter().GetResult();

                // Re-layer so this process hashes with the pepper the file holds.
                Auth.Infrastructure.Configuration.SecretConfigurationExtensions.AddDpapiSecrets(
                    builder.Configuration, bootDataProtection, secretManagementSettings.SecretFilePath);

                if (wrotePepper)
                {
                    Log.Information("Generated and persisted Argon2id password pepper (peppering enabled).");
                }
                else
                {
                    Log.Information(
                        "Another API process provisioned the Argon2id password pepper first; this process loaded it from the secrets file.");
                }
            }
        });
}

// Services
// Create password hasher first (needed for JwtTokenService and TotpService)
var passwordSettings = builder.Configuration.GetSection(PasswordSettings.SectionName).Get<PasswordSettings>()
    ?? new PasswordSettings();
var passwordHasher = new Argon2PasswordHasher(Options.Create(passwordSettings));
builder.Services.AddSingleton<IPasswordHasher>(passwordHasher);

// The process's one gate on concurrent Argon2id work (OI-329, owner decision D5 (a)): as many requests that run
// Argon2id at once as this machine has processors for them (its processors divided by the hasher's parallelism), four
// times that waiting, oldest first, for a second at most;
// past that a request is refused with the rate limiter's own 429 (CapacityRefusal, below). Sized from the machine
// once, here, not a setting, and the line it writes says what it allows. Every request whose handler reaches the
// hasher takes a permit before its handler runs (Argon2idGateBehavior, last in the MediatR pipeline), so a refusal
// spends nothing. One gate per process: several API processes on one machine would each have their own.
var argon2idGate = Argon2idGate.ForThisMachine(passwordSettings.Argon2Parallelism, TimeProvider.System);
argon2idGate.WriteStartupLine(Log.Logger);
builder.Services.AddSingleton<IArgon2idGate>(argon2idGate);

// Create JwtTokenService early so we can use its security key for JWT Bearer configuration
var jwtSettings = builder.Configuration.GetSection(JwtSettings.SectionName).Get<JwtSettings>()
    ?? new JwtSettings();

// Build a temporary service provider for the live JWT settings below
var tempServiceProvider = builder.Services.BuildServiceProvider();

// liveSettings makes token LIFETIMES hot (read per issue); issuer/audience/
// keys stay on the startup snapshot to match the validation parameters below.
// It signs with the keys "key material validation" loaded and checked (S12); it loads none itself.
JwtTokenService jwtTokenService = null!;
StartupStep.Run(
    "signing key load",
    () => jwtTokenService = new JwtTokenService(
        jwtSettings,
        signingKeys,
        tempServiceProvider.GetRequiredService<IOptionsMonitor<JwtSettings>>()));
builder.Services.AddSingleton<IJwtTokenService>(jwtTokenService);
// The record the account bar gives a person's rate-limit identity from (OI-326 PR D, owner's word on rows 484 (a)
// and 485 (a)): one slot per person in this process, so the bar signs at most once per person per eighth of an
// access-token lifetime, and renews an identity ahead before it ends.
builder.Services.AddSingleton<IRateLimitIdentityRecord, RateLimitIdentityRecord>();

// Token blacklist: one singleton behind both the interface and the concrete
// type (the background service needs the concrete LoadSnapshot for rehydration),
// with a write-behind channel and a durable-store background persister so
// revocations survive app-pool recycles. The background service loads the list in
// its StartAsync, before the server starts; it stays registered before the
// security posture check, whose first evaluation then knows how that load ended
// (X04). The status is what /ready and the posture read.
builder.Services.AddSingleton(_ => Channel.CreateUnbounded<TokenRevocation>(
    new UnboundedChannelOptions { SingleReader = true, SingleWriter = false }));
builder.Services.AddSingleton(sp => sp.GetRequiredService<Channel<TokenRevocation>>().Writer);
builder.Services.AddSingleton(sp => sp.GetRequiredService<Channel<TokenRevocation>>().Reader);
builder.Services.AddSingleton<TokenBlacklistService>();
builder.Services.AddSingleton<ITokenBlacklistService>(sp => sp.GetRequiredService<TokenBlacklistService>());
builder.Services.AddSingleton<RevocationRehydrationStatus>();
builder.Services.AddHostedService<TokenRevocationBackgroundService>();
builder.Services.AddSingleton<ICredentialHasher, KeyringCredentialHasher>();
builder.Services.AddSingleton<IIdentifierHasher, IdentifierHasher>();
// Confirmation codes are keyed-hashed rather than password-hashed, and never with
// Argon2id (OI-329, Q8). Singleton alongside the credential hasher it borrows: it
// holds no per-request state.
builder.Services.AddSingleton<IOtpHasher, HmacOtpHasher>();
builder.Services.AddSingleton<IPendingRegistrationHandle, PendingRegistrationHandle>();
// Scoped: the protector now rides the per-user crypto service (scoped DEK repo).
builder.Services.AddScoped<ITwoFactorSecretProtector, TwoFactorSecretProtector>();
builder.Services.AddScoped<IPerUserCryptoService, PerUserCryptoService>();
builder.Services.AddSingleton<IApiKeyGenerator, ApiKeyGenerator>();
builder.Services.AddSingleton<IWebhookKeyGenerator, WebhookKeyGenerator>();
// The clock TOTP codes are checked against: the system clock in the host, a
// fixed one in tests that prove which time step a code matched. TryAdd, because
// framework services may already have registered the same system clock.
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ITotpService>(sp => new TotpService(
    sp.GetRequiredService<IPasswordHasher>(),
    sp.GetRequiredService<TimeProvider>()));
// Machine keys (OI-128): ES256 key material, and the verifier of the assertions they sign.
builder.Services.AddSingleton<IMachineKeyMaterial, MachineKeyMaterial>();
builder.Services.AddSingleton<IClientAssertionVerifier, ClientAssertionVerifier>();
builder.Services.AddSingleton<IOtpGenerator, OtpGenerator>();
builder.Services.AddSingleton<ISecureTokenGenerator, SecureTokenGenerator>();
builder.Services.AddSingleton<IEnvironmentInfo, HostEnvironmentInfo>();
// Notification system: DB-managed templates rendered through Fluid, dispatched
// via channel strategies. Renderer/cache/factory are singletons (thread-safe,
// no per-request state); the service and rendering pipeline are scoped (repos).
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<ITemplateRenderer, FluidTemplateRenderer>();
builder.Services.AddSingleton<TemplateCache>();
builder.Services.AddSingleton<ITemplateCache>(sp => sp.GetRequiredService<TemplateCache>());
builder.Services.AddSingleton<ITemplateCacheInvalidator>(sp => sp.GetRequiredService<TemplateCache>());
builder.Services.AddSingleton<SmtpEmailSender>();
builder.Services.AddSingleton<IDirectEmailSender, DirectEmailSenderAdapter>();
builder.Services.AddSingleton<INotificationChannel, EmailNotificationChannel>();
builder.Services.AddSingleton<INotificationChannelFactory, NotificationChannelFactory>();
builder.Services.AddScoped<INotificationRenderer, NotificationRenderingService>();
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddSingleton<INotificationDispatchSignal, NotificationDispatchSignal>();
builder.Services.AddHostedService<NotificationTemplateStartupCheck>();
builder.Services.AddHostedService<NotificationOutboxDispatcher>();
builder.Services.AddHostedService<EmailLogoRenditionStartupTask>();
builder.Services.AddHostedService<PlatformTabIconStartupTask>();
builder.Services.AddSingleton<IImageStorageService, FileSystemImageStorageService>();
// The platform's fonts: WOFF2 files kept as uploaded, in the same uploads volume (fonts/).
builder.Services.AddSingleton<IFontStorageService, FileSystemFontStorageService>();
builder.Services.AddSingleton<IImageUrlComposer, ImageUrlComposer>();
// Logo writers store only an upload key the actor uploaded (and claim it in the
// uploads ledger), an https URL, or nothing. Scoped: it uses the ledger repository.
builder.Services.AddScoped<ImageReferenceGuard>();
// Privacy policy: rendered once when a revision is published. The file store
// writes the canonical Accounts-origin documents; the cache keeps the existing
// API read endpoint database-free. All three services are thread-safe singletons.
builder.Services.AddSingleton<IPolicyDocumentRenderer, PolicyDocumentRenderer>();
builder.Services.AddSingleton<IPolicyArtifactCache, PolicyArtifactCache>();
builder.Services.AddSingleton<IPolicyPublicationStore, FileSystemPolicyPublicationStore>();
builder.Services.AddScoped<PasswordValidator>();
builder.Services.AddScoped<IPermissionChecker, PermissionChecker>();
// Account deletion: the shared credential-kill primitive, the shared
// owned-organization and identifier-reservation rules, and the request /
// recovery / OTP pipelines used by every deletion flow.
builder.Services.AddScoped<ICredentialRevocationService, CredentialRevocationService>();
// The server's own signed memory of a prompt=login demand, so re-authentication
// is proved rather than assumed from the client having dropped the parameter.
builder.Services.AddSingleton<IStepUpTicketService, StepUpTicketService>();
// Its sibling for an application's two-step requirement (S23): the record of a
// redirect, which lets authorize end a loop. Its own keyring purpose and cookie.
builder.Services.AddSingleton<IAppMfaTicketService, AppMfaTicketService>();
// The one rule binding a provider sign-in's nonce to the browser it was issued
// to, shared by both anonymous endpoints that accept a provider ID token.
builder.Services.AddScoped<Auth.Application.Features.Authentication.Common.ExternalNonceGuard>();
builder.Services.AddScoped<Auth.Application.Features.Users.Common.OwnedOrganizationDeletionGuard>();
builder.Services.AddScoped<Auth.Application.Features.Users.Common.IdentifierReservationGuard>();
builder.Services.AddScoped<Auth.Application.Features.Users.Common.NewAccountWriter>();
builder.Services.AddScoped<Auth.Application.Features.Users.Common.NewAccountPassword>();
builder.Services.AddScoped<Auth.Application.Features.Users.CreateUsers.BulkAccountCreation>();
builder.Services.AddScoped<Auth.Application.Features.AccountDeletion.Common.AccountDeletionRequestor>();
builder.Services.AddScoped<Auth.Application.Features.AccountDeletion.Common.AccountDeletionRecoverer>();
// No principal may grant a permission it does not itself hold. Scoped, because
// it reads the actor's live permissions per request rather than trusting the
// token's claims, which outlive a revocation.
builder.Services.AddScoped<Auth.Application.Common.PermissionGrantGuard>();
// What an API key may carry, asked the same way at creation and at rotation (OI-128 PR B).
builder.Services.AddScoped<Auth.Application.Features.ApiKeys.Common.ApiKeyScopePolicy>();
// The one writer of a user's access grant to an application, shared by the
// application page's invitation and every grant at an application's scope.
builder.Services.AddScoped<Auth.Application.Common.ApplicationAccessWriter>();
builder.Services.AddScoped<Auth.Application.Common.EmailLogoRenditions>();
builder.Services.AddScoped<Auth.Application.Common.PlatformTabIcon>();
// Sign-in page designs: which design a page shows (the application's active one, else the
// platform's), the scope check every design endpoint starts with, and the sandboxed renderer
// with the save gate.
builder.Services.AddScoped<Auth.Application.Features.LoginDesigns.Common.EffectiveLoginDesign>();
builder.Services.AddScoped<Auth.Application.Features.LoginDesigns.Common.LoginDesignScope>();
builder.Services.AddScoped<Auth.Application.Features.LoginDesigns.Common.LoginDesignRenderer>();
// What the anonymous render endpoints serve, kept per design version, language and names in a
// size-bounded cache of its own, so a visitor never repeats a render that already ran.
builder.Services.AddSingleton<
    Auth.Application.Features.LoginDesigns.Common.ILoginDesignRenderCache,
    Auth.Infrastructure.LoginDesigns.LoginDesignRenderCache>();
// The three rules of every administrative action on an account (system account,
// covering authority, last full administrator), read live like the guard above.
builder.Services.AddScoped<Auth.Application.Common.AccountActionPolicy>();
builder.Services.AddScoped<Auth.Application.Common.OrganizationGrantGuard>();
// Assigning an application role to an organization member, directly or through an
// invitation, answers one check: enabled application, the role's application, no amplification.
builder.Services.AddScoped<Auth.Application.Common.OrganizationApplicationRoleCheck>();
// Where an accepted invitation sends the invitee (OI-192): only ever the application's own
// registration. Scoped, because it reads the issuer through IOptionsSnapshot.
builder.Services.AddScoped<Auth.Application.Common.ApplicationLaunchTarget>();
// The tiles a user can open: IAM's Home and a linked application's account bar read one list.
builder.Services.AddScoped<Auth.Application.Features.Users.GetMyApplications.MyApplicationsList>();
// Who may read an organization's directory through an application, and with which authority
// (OI-194): resolved once per request from the database, never from the token's permissions.
builder.Services.AddScoped<Auth.Application.Features.Organizations.ApplicationDirectory.ApplicationDirectoryAccess>();
// While TwoFactor:EnforceForPlatformAdmins is on, platform grants go only to
// accounts that already have their own second factor.
builder.Services.AddScoped<Auth.Application.Common.PlatformGrantFactorGuard>();
// Always, whatever that switch says: only to accounts that have a password or an authenticator app.
builder.Services.AddScoped<Auth.Application.Common.PasswordOrAppGuard>();
// And only from an administrator who has just proved who they are.
builder.Services.AddScoped<Auth.Application.Common.PlatformGrantProof>();
builder.Services.AddScoped<Auth.Application.Common.ApplicationRoleUsabilityCheck>();
builder.Services.AddScoped<Auth.Application.Common.OrganizationCreatorRoleCheck>();
// The default role for new members (OI-293 P3): both grants that let a person enter an application call it.
builder.Services.AddScoped<Auth.Application.Interfaces.IDefaultMemberRoleGranter, Auth.Application.Common.DefaultMemberRoleGranter>();
builder.Services.AddScoped<Auth.Application.Features.Organizations.OrganizationSetup.OrganizationSetupSession>();
// The consent page (OI-293 P5): whether a sign-in needs the person's agreement (authorize, at every
// sign-in), and what binds the page's two endpoints to the running sign-in request.
builder.Services.AddScoped<Auth.Application.Features.Authentication.DelegationConsents.DelegationConsentCheck>();
builder.Services.AddScoped<Auth.Application.Features.Authentication.Authorize.PendingAuthorizationSignIn>();
builder.Services.AddScoped<Auth.Application.Features.Authentication.DelegationConsents.DelegationConsentPage>();
builder.Services.AddScoped<Auth.Application.Features.AccountDeletion.Common.DeletionOtpService>();
// Step-up confirmation behind every destructive secret operation.
builder.Services.AddScoped<Auth.Application.Features.Secrets.Common.SecretOperationChallengeService>();
// The HMAC keyring's changes (S11): read the file's ring, spend the confirmation, save, swap.
builder.Services.AddScoped<Auth.Application.Features.Secrets.Common.HmacKeyringChangeService>();
// The signing keyring's changes (S12): the same steps, swapped into this process only over keys it loaded.
builder.Services.AddScoped<Auth.Application.Features.Secrets.Common.RsaKeyringChangeService>();
// The step-up binding of each keyring, looked up by the operation that confirms its changes.
builder.Services.AddScoped<Auth.Application.Features.Secrets.Common.IKeyringApproval, Auth.Application.Features.Secrets.Common.HmacKeyringApproval>();
builder.Services.AddScoped<Auth.Application.Features.Secrets.Common.IKeyringApproval, Auth.Application.Features.Secrets.Common.RsaKeyringApproval>();
builder.Services.AddScoped<Auth.Application.Features.Secrets.Common.KeyringApprovals>();
builder.Services.AddSingleton<IKeyMaterialGenerator, SharedKeyMaterialGenerator>();
// One-shot, config-gated (AccountDeletion:RunEncryptionMigration) re-encryption
// of TOTP secrets and phone numbers under per-user DEKs.
builder.Services.AddHostedService<EncryptionMigrationService>();
// Grace-period executor + daily retention/destruction sweep. The status is how
// /ready learns the sweep still runs, now that a sweep with nothing to delete
// writes no audit row.
builder.Services.AddSingleton<Auth.Infrastructure.AccountDeletion.RetentionSweepStatus>();
builder.Services.AddHostedService<Auth.Infrastructure.AccountDeletion.AccountDeletionWorker>();
// Empties the tables that fill with rows nobody reads again: expired tokens,
// spent authorization codes, dead sessions. Every repository already had a
// cleanup method and none had a caller, so they had grown since day one.
builder.Services.AddHostedService<Auth.Infrastructure.Maintenance.ExpiredDataCleanupWorker>();

// Breached-password policy. The HIBP client is always registered, and nothing here reads a
// setting at boot: whether the check runs is read per request (the evaluator's
// IOptionsSnapshot), and its deadline per call (the checker's IOptionsMonitor), so switching it
// on or off, or changing TimeoutMs, applies to the next request with no restart. The client's
// own Timeout is only the ceiling a deadline can reach. The client writes no log of its own:
// its request URI carries the first five hex characters of the new password's SHA-1, and the
// factory's handlers would write it inside the request's log scope (its path and id) at Information.
builder.Services.AddScoped<IPasswordWarningContext, PasswordWarningContext>();
builder.Services.AddScoped<IPasswordBreachEvaluator, PasswordBreachEvaluator>();
builder.Services.AddHttpClient<IBreachedPasswordChecker, HibpBreachedPasswordChecker>(client =>
{
    client.BaseAddress = new Uri("https://api.pwnedpasswords.com/");
    client.Timeout = TimeSpan.FromMilliseconds(BreachedPasswordCheckSettings.MaxTimeoutMs);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("AuthSystem-PwnedPasswords/1.0");
}).RemoveAllLoggers();

// Security posture: after startup and after every configuration reload, each contributor's
// state is written to the log when it changed (Warning in Production when a control is weaker
// than it ships or a dependency it needs does not answer). Later items add contributors here.
builder.Services.AddSingleton<ISecurityPostureContributor, BreachedPasswordPostureContributor>();
builder.Services.AddSingleton<ISecurityPostureContributor, KeyringPostureContributor>();
builder.Services.AddSingleton<ISecurityPostureContributor, AdminApiPostureContributor>();
// S24: email sending switched off while accounts depend on the emailed second factor.
builder.Services.AddSingleton<ISecurityPostureContributor, EmailCodeFactorPostureContributor>();
// X04: the token revocation list loaded at startup, and the lifetime and skew within their bounds.
builder.Services.AddSingleton<ISecurityPostureContributor, RevocationPostureContributor>();
// S20: a passkey switch-on that cannot run, and live passkeys of another RP ID.
builder.Services.AddSingleton<ISecurityPostureContributor, PasskeyPostureContributor>();
// Account-deletion and retention values applied other than as configured (outside their bounds).
builder.Services.AddSingleton<ISecurityPostureContributor, RetentionBoundsPostureContributor>();
// S02 PR D: Google offered while its code exchange cannot complete (no secret, no first-party origin).
builder.Services.AddSingleton<ISecurityPostureContributor, GoogleSignInPostureContributor>();
// S13: the bot check's mode, keys, reachability, pass rate and token-missing share.
builder.Services.AddSingleton<ISecurityPostureContributor, BotDefensePostureContributor>();
// S25: the IP data behind the sign-in comparison: the loaded pair, or why none is usable.
builder.Services.AddSingleton<ISecurityPostureContributor, RiskPostureContributor>();
// OI-332 PR 2 (IP8): the gateway check, the exempt paths, the forwarded-for trust, and the share of the gateway's
// proofs that do not verify, which the client-address resolver counts; the Secret keys page reads the same
// counter for its restart notice.
builder.Services.AddSingleton<GatewayProofCounter>();
builder.Services.AddSingleton<IGatewayProofCounts>(sp => sp.GetRequiredService<GatewayProofCounter>());
builder.Services.AddSingleton<ISecurityPostureContributor, ClientIpPostureContributor>();
builder.Services.AddHostedService<SecurityPostureCheck>();

// External Authentication
builder.Services.AddSingleton<IExternalAuthProvider, GoogleAuthProvider>();
// Apple: id-token validation (JWKS over HTTP) + the token lifecycle used for
// deletion-time revocation. Registered once and forwarded into the strategy
// collections so the factory resolves them with no type switches.
builder.Services.AddHttpClient<AppleAuthProvider>();
builder.Services.AddSingleton<IExternalAuthProvider>(sp => sp.GetRequiredService<AppleAuthProvider>());
builder.Services.AddSingleton<AppleClientSecretGenerator>();
builder.Services.AddHttpClient<AppleTokenRevocationService>();
builder.Services.AddSingleton<IExternalTokenLifecycle>(sp => sp.GetRequiredService<AppleTokenRevocationService>());
builder.Services.AddSingleton<IExternalAuthProviderFactory, ExternalAuthProviderFactory>();
// Google's token endpoint, for the code exchange of the Google sign-in (S02 PR D). One
// attempt, bounded by the client's timeout; an outage reaches the global handler (503).
// No redirect is followed and no cookie kept: a 3xx would make the client re-post the form,
// client secret and code included, to whatever host it names. A 3xx is then an answer
// without an OAuth body, which the exchanger treats as an outage.
builder.Services.AddHttpClient<IGoogleCodeExchanger, GoogleCodeExchanger>(client =>
{
    client.Timeout = GoogleCodeExchanger.Timeout;
    client.MaxResponseContentBufferSize = GoogleCodeExchanger.MaxResponseBytes;
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false,
    UseCookies = false,
});
// S13: Cloudflare Turnstile's siteverify. The per-call deadline (BotDefense:SiteverifyTimeoutMs,
// hot) decides, so the client's own timeout sits above its largest value. No redirect is
// followed and no cookie kept. One breaker per process (D5).
builder.Services.AddSingleton<BotDefenseCircuitBreaker>();
builder.Services.AddSingleton<BotDefenseOutageSignal>();
builder.Services.AddHttpClient<ITurnstileSiteverifyClient, TurnstileSiteverifyClient>(client =>
{
    client.Timeout = TurnstileSiteverifyClient.ClientTimeout;
    client.MaxResponseContentBufferSize = TurnstileSiteverifyClient.MaxResponseBytes;
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false,
    UseCookies = false,
});
builder.Services.AddScoped<IBotDefenseVerifier, TurnstileBotDefenseVerifier>();
builder.Services.AddScoped<BotDefenseFailurePolicy>();
builder.Services.AddSingleton<BotDefenseVerdictCounts>();
builder.Services.AddSingleton<IRequestOriginContext, RequestOriginContext>();
builder.Services.AddSingleton<IBotDefenseVerdictRecorder, BotDefenseVerdictRecorder>();
// Provider profile-picture import. The URL comes out of a provider-signed ID token
// rather than from user input, but it is still an outbound fetch on the sign-in
// path, so the handler refuses redirects, sends no cookies and does not decompress.
// Enabled/TimeoutMs/MaxBytes are read per call via IOptionsMonitor, so all three are
// hot; the time budget is applied per call rather than as HttpClient.Timeout for
// exactly that reason.
builder.Services.AddHttpClient<IExternalAvatarImporter, ExternalAvatarImporter>(client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd("AuthSystem-AvatarImport/1.0");
    client.DefaultRequestHeaders.Accept.ParseAdd("image/*");
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false,
    UseCookies = false,
    AutomaticDecompression = System.Net.DecompressionMethods.None
});

// OI-155 PR B2: OpenID Connect Back-Channel Logout 1.0. A path that ends sessions publishes
// SessionsEndedEvent; its handler queues one notice per session without waiting; the sender
// drains the queue in the background and posts a signed logout token to each application that
// registered an address. Best effort, in memory (ADR 0007): the refresh refusal is the backstop.
// The named client refuses redirects, cookies, decompression and proxies, and checks every
// address at connect time (loopback only in Development; private networks allowed).
var backchannelLogoutAllowsLoopback = builder.Environment.IsDevelopment();
builder.Services.AddSingleton(Auth.Infrastructure.Authentication.BackchannelLogout.BackchannelLogoutOptions.Default with
{
    // http on a loopback host is sent to, as the guard below allows loopback: Development only.
    AllowLoopback = backchannelLogoutAllowsLoopback,
});
builder.Services.AddSingleton<Auth.Infrastructure.Authentication.BackchannelLogout.BackchannelLogoutCounters>();
builder.Services.AddSingleton<Auth.Infrastructure.Authentication.BackchannelLogout.BackchannelLogoutQueue>();
builder.Services.AddSingleton<IBackchannelLogoutQueue>(sp =>
    sp.GetRequiredService<Auth.Infrastructure.Authentication.BackchannelLogout.BackchannelLogoutQueue>());
builder.Services.AddSingleton<Auth.Infrastructure.Authentication.BackchannelLogout.BackchannelLogoutTargetResolver>();
builder.Services.AddSingleton<Auth.Infrastructure.Authentication.BackchannelLogout.BackchannelLogoutDelivery>();
builder.Services.AddHostedService<Auth.Infrastructure.Authentication.BackchannelLogout.BackchannelLogoutSender>();
builder.Services.AddHttpClient(Auth.Infrastructure.Authentication.BackchannelLogout.BackchannelLogoutDelivery.HttpClientName, client =>
{
    // Each attempt carries its own deadline (BackchannelLogoutOptions.AttemptTimeout).
    client.Timeout = Timeout.InfiniteTimeSpan;
    client.DefaultRequestHeaders.UserAgent.ParseAdd(Auth.Infrastructure.Authentication.BackchannelLogout.BackchannelLogoutHttp.UserAgent);
})
.ConfigurePrimaryHttpMessageHandler(() =>
    Auth.Infrastructure.Authentication.BackchannelLogout.BackchannelLogoutHttp.CreatePrimaryHandler(backchannelLogoutAllowsLoopback))
// The record of delivery is the sender's one line per attempt (D-B2-2 (a)), not the factory's
// four lines per request around it.
.RemoveAllLoggers();

// Integration Events
builder.Services.AddSingleton<Auth.Application.IntegrationEvents.IIntegrationEventPublisher,
    Auth.Infrastructure.IntegrationEvents.NoOpIntegrationEventPublisher>();

// Shared Application Services
builder.Services.AddScoped<ILoginResponseBuilder, LoginResponseBuilder>();
// The one reader of the IdP session cookie (OI-154): authorize, the organization
// step, end-session and the refresh cookie's lifetime all ask it. Scoped, for the
// settings snapshot it reads the idle limit from.
builder.Services.AddScoped<IIdpSessionReader, IdpSessionReader>();
// The token endpoint's one private_key_jwt client authenticator (OI-171): every grant that
// authenticates a client asks it, with the key purpose the grant requires. Scoped, for the
// settings snapshot it reads the issuer from.
builder.Services.AddScoped<IClientAuthenticator, ClientAuthenticator>();
// Run by the console's settings save and reset before they change the idle limit.
builder.Services.AddScoped<IIdpSessionIdleLimitChange, IdpSessionIdleLimitChange>();
builder.Services.AddScoped<IPasskeyRpIdChange, PasskeyRpIdChange>();
// Whether a sign-in came from a browser page: only then is it tied to its IAM session.
builder.Services.AddScoped<IBrowserSignInContext, RequestOriginBrowserSignInContext>();
// OI-332: the one source of a request's client address. The forwarding key and Gateway:ForwardedForTrust
// are read once, here: the key from the secrets file loaded above, the trust from files alone (the
// database never loads it), so a change to either needs a restart. Under Legacy every start says, in a
// Warning, that the address of a request without a gateway proof is what the request states. A trust that
// is neither of its names (ForwardedForTrustSetting), or a key too short to keep a proof unguessable
// (ForwardedForProof.FromKey), stops the start with one Fatal line.
var forwardedForTrust = ForwardedForTrust.GatewayProof;
StartupStep.Run(
    "forwarded-for trust",
    () => forwardedForTrust = ForwardedForTrustSetting.Read(builder.Configuration, Log.Logger));
ForwardedForProof? forwardedForProof = null;
StartupStep.Run(
    "forwarding-key check",
    () => forwardedForProof = ForwardedForProof.FromKey(builder.Configuration[ForwardedForProof.KeyConfigurationKey]));
builder.Services.AddSingleton<IClientAddressResolver>(sp => new ClientAddressResolver(
    forwardedForProof,
    forwardedForTrust,
    sp.GetRequiredService<ILogger<ClientAddressResolver>>(),
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<GatewayProofCounter>()));
// The trust the resolver runs with, for the posture that reports it (OI-332 PR 2): not the file's, which reloads.
builder.Services.AddSingleton(new ForwardedForTrustInForce(forwardedForTrust));
// And the key it runs with, by fingerprint alone, for the Secret keys page's restart notice (OI-332 PR 2, R2-17).
builder.Services.AddSingleton(new ForwardingKeyInForce(
    ForwardingKeyInForce.FingerprintOf(builder.Configuration[ForwardedForProof.KeyConfigurationKey])));
// S25 (AD2): the request's client address and where it was learned, for the sign-in comparison.
builder.Services.AddScoped<IRequestClientAddress, RequestClientAddress>();
builder.Services.AddScoped<IAccountLockout, AccountLockout>();
// S13 (D7): the one place a password reset link is issued, for the anonymous request and the
// two signed-in ones.
builder.Services.AddScoped<IPasswordResetLinkIssuer, PasswordResetLinkIssuer>();
// The second factor's consecutive-failure limit (Password:ConsecutiveFailureLimit,
// hot) and its one transition signal; read by the verifier and the administrator's
// reset gate alike.
builder.Services.AddScoped<ISecondFactorLockout, SecondFactorLockout>();
// Who could reset an account's second factor now: the recipients of its hard-lock notice.
builder.Services.AddScoped<Auth.Application.Features.Users.ResetUserTwoFactor.TwoFactorResetAdministrators>();
// Scopes a token's roles and permissions to the application it is minted for,
// on both the mint and the refresh path.
builder.Services.AddScoped<ITokenClaimsResolver, TokenClaimsResolver>();
// Whether a revocation reaches an access token (its jti, its session, the person's sign-out of
// everything): one check for introspection and the token-exchange grant (OI-293).
builder.Services.AddScoped<IAccessTokenRevocationCheck, AccessTokenRevocationCheck>();
// Whether a platform administrator's token carries platform authority:
// TwoFactor:EnforceForPlatformAdmins, read at every mint (sign-in and refresh),
// so it is hot. The one decision both mint sites call.
builder.Services.AddScoped<IPlatformMfaPolicy, PlatformMfaPolicy>();
// What an application that requires two-step verification asks of a session (S23,
// AM2): read at authorize; the account's factor only when the flag is on.
builder.Services.AddScoped<IApplicationMfaPolicy, ApplicationMfaPolicy>();
// One "enforced because the settings are not loaded" warning per process, not per request.
builder.Services.AddSingleton<EnforcedSettingsWarning>();
builder.Services.AddScoped<ITwoFactorChallengeService, TwoFactorChallengeService>();
// Reserve-then-verify for second-factor codes. One proof strategy per
// SecondFactorMethod; the verifier picks it by the method it declares.
builder.Services.AddScoped<ISecondFactorVerifier, SecondFactorVerifier>();
builder.Services.AddScoped<ISecondFactorProofStrategy, TotpProofStrategy>();
builder.Services.AddScoped<ISecondFactorProofStrategy, RecoveryCodeProofStrategy>();
// The emailed code as a second factor (S24): its own strategy and counter, and the
// one sender of its codes, which reads Email:Enabled and the code's lifetime per request.
builder.Services.AddScoped<ISecondFactorProofStrategy, EmailCodeProofStrategy>();
builder.Services.AddScoped<IEmailCodeSender, EmailCodeSender>();
// The proof that the emailed code may go — switched off, or replaced by an
// authenticator app: one service, so both ask for exactly the same proof.
builder.Services.AddScoped<AccountEmailCodeChallenge>();
builder.Services.AddScoped<EmailCodeFactorProof>();
// A recent sign-in before any change to the second factor:
// TwoFactor:ReauthenticationMaxAgeMinutes, read per call, so it is hot. A proof inside the
// session counts only for the tokens issued after it, so the guard reads the request's iat.
builder.Services.AddScoped<IReauthenticationGuard, ReauthenticationGuard>();
builder.Services.AddScoped<ICurrentAccessToken, RequestAccessToken>();
// The window a signed-in person proves themself again in, with no new sign-in: the one read of
// what the account must prove, and the password door it shares with the password sign-in.
builder.Services.AddScoped<ReauthenticationPolicy>();
builder.Services.AddScoped<PasswordDoor>();
// The code an account with no second factor enters before it binds its first one:
// required while Email:Enabled is on, read per call.
builder.Services.AddSingleton<FirstFactorEmailProofPolicy>();
builder.Services.AddScoped<FirstFactorEmailProof>();
// What a matched sign-in code's address leads to (OI-215): one classification for the
// verify, sign-in and recovery steps. Scoped: it reads the Registration switches per request.
builder.Services.AddScoped<EmailCodeAccountResolver>();
builder.Services.AddScoped<EmailCodeCheck>();
builder.Services.AddScoped<EmailCodeStartMessages>();
// Whether a code sign-in must also prove the password: platform claims, never the
// enforcement switch (OI-215, T4 (a)).
builder.Services.AddScoped<EmailCodeFullProofRule>();
// The secret a new authenticator app is set up with: the first one, or a replacement.
builder.Services.AddScoped<AuthenticatorKeyFactory>();
builder.Services.AddScoped<IPersonalOrganizationCreator, PersonalOrganizationCreator>();
// Every door that creates a Users row consumes the address's pending
// verify-first registration through this; the completion step alone
// consumes inside its own transaction.
builder.Services.AddScoped<IPendingRegistrationConsumer, Auth.Application.Features.Authentication.Common.PendingRegistrationConsumer>();

// Authorization
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
builder.Services.AddScoped<IAuthorizationHandler, PermissionRequirementHandler>();
// A refusal of a token whose platform authority is withheld for a missing second
// factor answers 403 TwoFactor.RequiredByPolicy; every other result is unchanged.
builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, MfaForbiddenResultHandler>();
builder.Services.AddHttpContextAccessor();

// MediatR
builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssemblyContaining<Program>();
    cfg.RegisterServicesFromAssemblyContaining<IPasswordHasher>();
    // An event handler that throws neither fails the act that is already saved nor silences the handlers
    // after it: one Error line, for every publish (OI-341).
    cfg.NotificationPublisherType = typeof(Auth.Infrastructure.IsolatingNotificationPublisher);
    cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(Auth.Application.Behaviors.LoggingBehavior<,>));
    cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(Auth.Application.Behaviors.ValidationBehavior<,>));
    // An administrator's request that cannot be taken back, or that opens the platform further, needs a
    // recent proof of who is asking. Its type constraint keeps it to the requests marked INeedsRecentSignIn.
    cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(Auth.Application.Behaviors.RecentSignInBehavior<,>));
    // S13: after validation, before every handler, so before any database work. Only the four
    // commands marked IBotProtectedRequest are checked; every other request passes through.
    cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(Auth.Application.Behaviors.BotDefenseBehavior<,>));
    // OI-329 F1: the breach corpus is asked about a request's candidate password before the request takes an
    // Argon2id permit, so no permit waits on that outside call; the handler decides from the kept answer.
    cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(Auth.Application.Behaviors.PasswordBreachCheckBehavior<,>));
    // OI-329: last, so the Argon2id permit is held for the handler alone, never while the bot check asks its
    // provider. Its type constraint keeps it to the requests marked IArgon2idWork.
    cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(Auth.Application.Behaviors.Argon2idGateBehavior<,>));
});

// FluentValidation
builder.Services.AddValidatorsFromAssemblyContaining<Program>();
builder.Services.AddValidatorsFromAssemblyContaining<PasswordValidator>();

// Localization
builder.Services.AddAuthLocalization();

// Controllers with JSON options
builder.Services.AddControllers(options =>
    {
        // Surfaces non-blocking password warnings (Warn mode) as an X-Password-Warning response header.
        options.Filters.Add<PasswordWarningResultFilter>();
        // A sign-in attempt the sign-in allowance refused inside its handler is answered with the
        // rate limiter's own refusal, before any other filter writes (OI-326 B1).
        options.Filters.Add<SignInAllowanceResultFilter>(SignInAllowanceResultFilter.FilterOrder);
        // An act that has started is finished and recorded, even when its caller leaves (OI-341).
        StartedActFilter.Register(options);
    })
    .AddJsonOptions(options => ApiJsonOptions.Apply(options.JsonSerializerOptions))
    // Every error is one problem+json shape (ADR 0001): handler results, model-state 400s,
    // exceptions and the framework's empty 4xx/5xx alike.
    .AddApiErrorContract();

// API Versioning
builder.Services.AddApiVersioning(options =>
{
    options.DefaultApiVersion = new ApiVersion(1, 0);
    options.AssumeDefaultVersionWhenUnspecified = true;
    options.ReportApiVersions = true;
    options.ApiVersionReader = ApiVersionReader.Combine(
        new UrlSegmentApiVersionReader(),
        new HeaderApiVersionReader("X-Api-Version"),
        new QueryStringApiVersionReader("api-version"));
})
.AddMvc()
.AddApiExplorer(options =>
{
    options.GroupNameFormat = "'v'VVV";
    options.SubstituteApiVersionInUrl = true;
});

// JWT Authentication: the platform scheme (the default) and the userinfo scheme, both built
// by AccessTokenValidation so the two can never drift apart (X11). They, revocation,
// introspection and the readiness probe (X03) read their keys from the signer's key set (S12).
builder.Services.AddAuthSystemBearerSchemes(jwtSettings, jwtTokenService.SigningKeys);

builder.Services.AddAuthorization();

// The allowance of client assertions that did not verify, per address (OI-178):
// the token endpoint verifies assertions before its limiter, and this bounds the
// database reads one address can cause. Sized by the token endpoint's own
// per-address budget, read once per reservation (OI-326 B2). A key that verified from a
// /64 excuses that /64 from its /48 for as long as the longest-lived token its assertion
// obtains (D4 (b)), read from the live token settings as the token service reads them, so a
// server that keeps its token valid keeps its excuse.
builder.Services.AddSingleton(services =>
{
    var tokens = services.GetRequiredService<IOptionsMonitor<JwtSettings>>();
    return new TokenAssertionFailureBudget(
        () => settingsVersion(),
        () => new FixedWindowBudget(
            builder.Configuration.GetValue("RateLimiting:TokenPermitLimit", 300),
            builder.Configuration.GetValue("RateLimiting:TokenWindowSeconds", 60)),
        excuseLifetime: () => TokenAssertionFailureBudget.ExcuseLifetime(tokens.CurrentValue));
});

// Each verified client assertion counts on its application's budget once (OI-178);
// a copy counts on its address.
builder.Services.AddSingleton<TokenAssertionSightings>();

// The sign-in failure allowance (OI-326 B1, owner decisions Q2 and Q3 (b)): the anonymous
// endpoints of the "login" policy count the attempts that fail, per network and per /48, and
// each thing a right secret proves (an account, an invitation, an emailed code's row, a person at
// a provider) counts its successes. Both at the "login" policy's own numbers, read when a window
// opens: no new setting. SignInAllowanceMiddleware reserves the place before the limiter; the
// handlers mark a success, naming what it proved, through ISignInAllowance.
FixedWindowBudget LoginAllowance() => new(
    builder.Configuration.GetValue("RateLimiting:LoginPermitLimit", 20),
    builder.Configuration.GetValue("RateLimiting:LoginWindowSeconds", 60));

// How long a pending authorization request lives, as the authorization endpoint stores it: the
// window of R1's ceiling (OI-326 PR E), read when it is used.
TimeSpan AuthorizationRequestLifetime() => new IdentityProviderSettings
{
    AuthorizationRequestLifetimeMinutes = builder.Configuration.GetValue(
        $"{IdentityProviderSettings.SectionName}:{nameof(IdentityProviderSettings.AuthorizationRequestLifetimeMinutes)}",
        new IdentityProviderSettings().AuthorizationRequestLifetimeMinutes)
}.AuthorizationRequestLifetime;
builder.Services.AddSingleton(_ => new SignInFailureBudget(() => settingsVersion(), LoginAllowance));
builder.Services.AddSingleton(_ => new SignInSuccessWindows(() => settingsVersion(), LoginAllowance));
builder.Services.AddScoped<SignInAttemptContext>();
builder.Services.AddScoped<ISignInAllowance>(sp => sp.GetRequiredService<SignInAttemptContext>());
builder.Services.AddScoped<ISignInAllowanceBotCheck>(sp => sp.GetRequiredService<SignInAttemptContext>());
// A request the Argon2id gate refused before its handler ran (OI-329): the result filter answers it with the rate
// limiter's own 429, and a sign-in attempt refused so gives its place back uncounted.
builder.Services.AddScoped<CapacityRefusal>();
builder.Services.AddScoped<ICapacityRefusal>(sp => sp.GetRequiredService<CapacityRefusal>());

// The OAuth authorization endpoint and its resume (OI-326 PR E), in place of the "authorize" policy,
// which counted every request on its network: R1 counts in the database the pending requests one
// network holds, and its /48 at fifty times (Q5), and a completed request on the person whose sign-in
// completed it; a resume, which writes no new pending request, is not counted (owner, row 473). R1's number
// is the policy's: the login policy's permits for each of its windows in a request's lifetime
// (AuthorizationRequestCeiling), read when it is used, 1,200 live requests with the defaults. Every code issued
// to a live session first takes one from its person's window in the class the browser request barrier counts
// its request in, in memory, per process, at the login policy's own numbers, 20 a minute with the defaults
// (owner, row 487). A refusal is the rate limiter's own 429 (SignInAllowanceResultFilter). A partition the
// database found full is refused in memory for one login window at most (FullPendingPartitions), so a flood
// counts there at most once per login window in each instance.
FixedWindowBudget AuthorizationRequestNumbers() => AuthorizationRequestCeiling.For(LoginAllowance(), AuthorizationRequestLifetime());
builder.Services.AddSingleton(sp => new AuthorizationCodeBudget(
    () => settingsVersion(), LoginAllowance, sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton(_ => new FullPendingPartitions(LoginAllowance));
builder.Services.AddScoped(sp => new AuthorizationRequestLimits(
    sp.GetRequiredService<IHttpContextAccessor>(), sp.GetRequiredService<AuthorizationCodeBudget>(), AuthorizationRequestNumbers,
    sp.GetRequiredService<FullPendingPartitions>()));
builder.Services.AddScoped<IAuthorizationRequestLimits>(sp => sp.GetRequiredService<AuthorizationRequestLimits>());

// The sign-in page's passkey lookups one network may have unanswered (OI-326 B2), at the
// "passkey-lookup" policy's own numbers, read once per lookup: no new setting.
// PasskeyLookupAllowanceMiddleware takes the place before the limiter; the lookup names the
// account it asked about through IPasskeyLookupAllowance, and a sign-in of that account from the
// same network gives the place back (SignInAttemptContext).
FixedWindowBudget PasskeyLookupAllowanceNumbers() => new(
    builder.Configuration.GetValue("RateLimiting:PasskeyLookupPermitLimit", 20),
    builder.Configuration.GetValue("RateLimiting:PasskeyLookupWindowSeconds", 60));
builder.Services.AddSingleton(_ => new PasskeyLookupAllowance(() => settingsVersion(), PasskeyLookupAllowanceNumbers));
builder.Services.AddScoped<PasskeyLookupContext>();
builder.Services.AddScoped<IPasskeyLookupAllowance>(sp => sp.GetRequiredService<PasskeyLookupContext>());

// The token-exchange grant's audit keeps the first exchange of each session into each
// application (OI-293); this process remembers which pairs it already audited.
builder.Services.AddSingleton<Auth_API.Modules.AuditLog.TokenExchangeAuditRecord>();

// S13 (BD6, RL1 "bot-fallback"): while the bot check cannot run, a sign-in, a code start or a
// reset request goes on this many times per address and window. A policy with no endpoint: the
// bot-check behavior takes the permit. Read when a window opens; the key carries the settings
// version, as the named policies' keys do.
builder.Services.AddSingleton<IBotFallbackLimiter>(_ => new BotFallbackLimiter(
    () => settingsVersion(),
    () => new FixedWindowBudget(
        builder.Configuration.GetValue("RateLimiting:BotFallbackPermitLimit", 5),
        builder.Configuration.GetValue("RateLimiting:BotFallbackWindowSeconds", 300))));

// The /48 buckets of every rate-limit policy below that counts a network (OI-326, Q5); each
// policy names its own. Disposed when the host stops.
var rateLimitWideLayer = new RateLimitWideLayer();

// Rate Limiting
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // Every address a policy counts on is the request's client address
    // (IClientAddressResolver, OI-332): the X-Forwarded-For value the gateway proved,
    // else the connection's own address. Behind the gateway every request shares one
    // internal peer address (hairpin), so a gateway that proves no address collapses
    // every per-client bucket into a single global one. A global bucket on an auth
    // path is collective punishment and a self-inflicted DoS — never do it here.

    // What a request counts on is its RateLimitSubject (OI-326, OI-149): the signed-in
    // person on an endpoint that requires one; otherwise the client's network, an IPv4
    // address or an IPv6 /64, whose /48 also counts at fifty times the policy's number
    // (RateLimitWideLayer). An endpoint anyone may call counts on the network even when
    // the request carries a valid token (I1): counted on the token's holder, every
    // account an attacker opened would be a fresh bucket for guessing someone else's
    // password.

    // Partition keys are stamped with the system-settings version: limits are
    // read live, but a partition caches its limiter on first hit — the stamp
    // makes changed limits take effect via fresh partitions while old ones
    // idle out.

    // There is deliberately NO general/default policy. A "fixed" policy once
    // existed here reading RateLimiting:PermitLimit/WindowSeconds/QueueLimit, but
    // no endpoint was ever attached to it and no GlobalLimiter was set, so those
    // three settings throttled nothing while the console offered them as live
    // controls. Attaching it globally is not the fix — see the note above on why a
    // shared bucket on an auth surface is a self-inflicted DoS. Limits are applied
    // per endpoint group below; a new group gets its own named policy plus its own
    // registry fields.

    var wide = rateLimitWideLayer;

    // The subject of the address-or-person policies below: the signed-in person where the
    // endpoint requires one, the network otherwise (RateLimitSubject.Caller). A signed-in action
    // that mails another person's address carries [RateLimitByNetwork] and counts on the network.
    RateLimitSubject Caller(HttpContext httpContext) =>
        RateLimitSubject.Caller(httpContext, RateLimitAddress.Parse(httpContext.ResolveClientAddress().Address));

    // Interactive auth endpoints (login, external-login, verify-email,
    // forgot-password, 2FA, invitation accept) and the signed-in actions that prove a
    // credential or change one (step-up, reauthentication, second factor, passkeys). The
    // OAuth token and revocation endpoints are NOT here: they have the "token" policy
    // below. One layer of a layered defense: throttling here plus per-account lockout
    // in the login handler (Password:MaxFailedAttempts). An anonymous endpoint counts the
    // attempts that fail, on its network (OI-326 B1), so one network cannot brute force,
    // and a single account locks after N failures: SignInAllowanceMiddleware decided
    // before this runs, so its attempts pass without a window, or are refused when the
    // network's failures and running attempts fill the same number. A signed-in action
    // counts each attempt on its person, so people behind one address do not share it.
    options.AddPolicy("login", httpContext =>
        SignInAdmission.Of(httpContext) is { } signIn
            ? signIn.Partition(settingsVersion())
            : Caller(httpContext).FixedWindow($"v{settingsVersion()}:", wide, "login", () => new FixedWindowRateLimiterOptions
            {
                PermitLimit = builder.Configuration.GetValue("RateLimiting:LoginPermitLimit", 20),
                Window = TimeSpan.FromSeconds(builder.Configuration.GetValue("RateLimiting:LoginWindowSeconds", 60)),
                QueueLimit = 0
            }));

    // The OAuth token endpoint (POST auth/token) and token revocation (POST
    // auth/revoke), split out of the login policy above (OI-171). A second
    // bucket beside it, not a loosening of it: a named policy owns its own
    // partitions, so spending one never spends the other.
    //
    // Its seven endpoints: POST auth/token, POST auth/revoke, POST
    // auth/end-session/server (OI-183), since OI-326 B2 POST auth/refresh, GET
    // auth/end-session and POST auth/logout/cookie, and since OI-326 PR D POST
    // auth/end-session, which manage a session by a 256-bit token or the sign-on cookie
    // and create nothing. The gateway carries the first six on "token" routes of its own,
    // the three B2 moved since OI-326 PR C; POST auth/end-session stays on its auth route.
    //
    // Why it exists: one server address carries many people's renewals. A
    // server-side web application (a Backend-for-Frontend) or a fleet of
    // machine clients behind one address sends every user's code exchange and
    // every refresh from that address, so with 15-minute access tokens about
    // 300 signed-in people already need 20 refreshes a minute — the whole
    // sign-in allowance — and beyond that people are refused and signed out.
    // Widening the login pair to serve them would loosen the password throttle
    // for everyone, because it was the same bucket.
    //
    // Why a high number costs nothing here: nothing at this endpoint can be
    // guessed. Authorization codes and refresh tokens are 256-bit values, a
    // client assertion is a signature, and no password is ever checked. Still
    // per client address, so one address cannot spend another's budget.
    //
    // The gateway has a matching "token" policy in front of this one, on routes
    // of its own for the first three. Both must move together: the lower one is
    // what a client meets.
    //
    // Per application, once verified (OI-178): a server-side application or a
    // machine client whose client assertion verifies counts on its application's
    // budget, not its address's, so one server renewing thousands of people's
    // tokens is not held to one address's allowance. Only a verified assertion
    // reaches that budget, so nobody without the application's key can spend it.
    // Which budget a request counts in is decided before this runs, by
    // TokenClientClassificationMiddleware; revocation and every request without a
    // verified assertion count per address, exactly as before.
    //
    // GET end-session from another site, as a navigation or in a frame, counts per address in the
    // partition the browser request barrier counts it apart in (OI-326 B3, rows 475 and 478), which
    // TokenRequestClass.Of reads: a page that keeps sending browsers there never spends the
    // network's own refreshes.
    //
    // Per person, on the four session endpoints (OI-326 PR D, row 483): a request whose rate-limit
    // identity cookie verified counts on the person it names, at the address's numbers and with no /48
    // layer, in the barrier's partition when there is one, so an office's sign-outs and renewals are
    // not one network's allowance. RateLimitIdentityMiddleware decided before this runs.
    options.AddPolicy("token", httpContext =>
        TokenRequestClass.Of(httpContext).Partition(
            settingsVersion(),
            RateLimitAddress.Parse(httpContext.ResolveClientAddress().Address),
            wide,
            "token",
            perAddress: () => new FixedWindowBudget(
                builder.Configuration.GetValue("RateLimiting:TokenPermitLimit", 300),
                builder.Configuration.GetValue("RateLimiting:TokenWindowSeconds", 60)),
            perApplication: () => new FixedWindowBudget(
                builder.Configuration.GetValue("RateLimiting:TokenApplicationPermitLimit", 3000),
                builder.Configuration.GetValue("RateLimiting:TokenApplicationWindowSeconds", 60))));

    // Registration, split out of the login policy above. Not a loosening of that
    // policy — a second bucket beside it: a named policy owns its own partitions,
    // so an IP spending its registration allowance still has its full login
    // allowance, and vice versa. That separation is the point. Registration
    // demand is an event (a launch, a campaign) while sign-in demand is a habit,
    // and while the two shared one bucket the only way to serve a registration
    // surge was to widen the bucket that also held sign-in, account recovery
    // and the deletion challenges (and, until OI-171, the OAuth token endpoint).
    //
    // The number is a deployment fact, not a constant: what one IP may spend
    // here has to be read against how many client addresses the traffic arrives
    // from and what the hashing costs. This limit does not raise capacity; it
    // stops standing far below it. See the console hint, which carries the
    // arithmetic an operator needs to size it for their own deployment.
    //
    // The gateway has a matching "register" policy in front of this one. Both
    // must move together: every request passes the edge first, so this limit
    // alone is invisible.
    options.AddPolicy("register", httpContext =>
        Caller(httpContext).FixedWindow($"v{settingsVersion()}:", wide, "register", () => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("RateLimiting:RegisterPermitLimit", 200),
            Window = TimeSpan.FromSeconds(builder.Configuration.GetValue("RateLimiting:RegisterWindowSeconds", 60)),
            QueueLimit = 0
        }));

    // The second and third requests of a verify-first sign-up: the code check
    // and the completion. Their own budget rather than a wider "register",
    // because only the start step produces a message. One number for all three
    // would either triple the mail one address can cause — the start step is
    // the whole of what the register budget was sized against — or, kept at
    // the old number, refuse a sign-up at its second step. Sized at twice the
    // register limit: a sign-up needs exactly one check and one completion. A
    // wrong code is refused by the code's own five-attempt gate long before
    // this bucket is, so this is quota hygiene, not the guessing defence.
    //
    // The gateway has a matching "registration-followup" policy in front of
    // this one, on its own route. Both must move together, as for "register".
    options.AddPolicy("registration-followup", httpContext =>
        Caller(httpContext).FixedWindow($"v{settingsVersion()}:", wide, "registration-followup", () => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("RateLimiting:RegistrationFollowupPermitLimit", 400),
            Window = TimeSpan.FromSeconds(builder.Configuration.GetValue("RateLimiting:RegistrationFollowupWindowSeconds", 60)),
            QueueLimit = 0
        }));

    // What the sign-in and sign-up PAGES spend before anyone signs in: opening a
    // sign-in page spends the list of enabled external providers and, where passkeys
    // are on, the passkey options; each Google or Apple click then spends one nonce,
    // asked for inside the click (Google two when its first ask fails). None carries
    // a credential, none can be guessed at, and the nonce endpoint touches no
    // database — it returns a random value and a keyed hash of it.
    //
    // Split out of the login policy because they were being counted as sign-in
    // attempts. Opening the sign-up page spent two of that policy's twenty, and
    // completing a registration spent a third on the verification step, so a
    // shared address — an office, a campus, a mobile carrier — was capped at
    // roughly six completed sign-ups a minute no matter what the registration
    // limit said. The registration limit was raised to two hundred on measured
    // evidence and could never be reached from a browser, because this bucket ran
    // out first. That is the same mistake the registration split corrected, one
    // endpoint further along: page rendering is not authentication, and a bucket
    // sized to slow down guessing has no business holding it.
    options.AddPolicy("sign-in-page", httpContext =>
        Caller(httpContext).FixedWindow($"v{settingsVersion()}:", wide, "sign-in-page", () => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("RateLimiting:SignInPagePermitLimit", 60),
            Window = TimeSpan.FromSeconds(builder.Configuration.GetValue("RateLimiting:SignInPageWindowSeconds", 60)),
            QueueLimit = 0
        }));

    // The sign-in page's question after the address (OI-280, D-S20-10): does this
    // address have a live passkey here? Its own bucket, for two reasons. On the
    // login policy every check would spend one of the twenty sign-in attempts per
    // address - the mistake the sign-in-page split above corrected. And on the
    // sign-in-page policy it would be priced as page rendering, while it answers
    // about an account: the owner accepted that a stranger can ask, at this rate
    // (D-S20-10), and this number is what bounds it. Twenty a minute equals the
    // login budget, so it never limits a sign-in more than the password door does.
    //
    // The gateway has a matching "passkey-lookup" policy in front of this one, on
    // its own route. Both must move together: the lower one is what a client meets.
    //
    // OI-326 B2: the anonymous lookup counts only the lookups that no sign-in of the account it
    // asked about, from the same network and in the window, answered (PasskeyLookupAllowance,
    // at these same numbers). The allowance decided before this runs, so its lookups pass without
    // a window, or are refused with the window's wait. The gateway still counts every lookup.
    options.AddPolicy("passkey-lookup", httpContext =>
        PasskeyLookupAdmission.Of(httpContext) is { } lookup
            ? lookup.Partition(settingsVersion())
            : Caller(httpContext).FixedWindow($"v{settingsVersion()}:", wide, "passkey-lookup", () => new FixedWindowRateLimiterOptions
            {
                PermitLimit = builder.Configuration.GetValue("RateLimiting:PasskeyLookupPermitLimit", 20),
                Window = TimeSpan.FromSeconds(builder.Configuration.GetValue("RateLimiting:PasskeyLookupWindowSeconds", 60)),
                QueueLimit = 0
            }));

    // The Google sign-in's code exchange (S02 PR D: POST auth/external/google/code), which
    // turns the one-time code Google sent to an app's callback page into the ID token. Its own
    // bucket rather than the login one: a Google sign-in already spends one login permit at
    // external-login, and on the same bucket it would spend two of the twenty. Per client
    // address like the login family. Nothing can be guessed here (Google refuses any code it
    // did not issue for this client and verifier); what this bounds is how often one address
    // can make this process call Google, which is the only cost of the endpoint.
    //
    // The gateway forwards it on a route of its own (external-code-route) under its "api"
    // policy, so this is the binding limit.
    options.AddPolicy("external-code", httpContext =>
        Caller(httpContext).FixedWindow($"v{settingsVersion()}:", wide, "external-code", () => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("RateLimiting:ExternalCodePermitLimit", 20),
            Window = TimeSpan.FromSeconds(builder.Configuration.GetValue("RateLimiting:ExternalCodeWindowSeconds", 60)),
            QueueLimit = 0
        }));

    // Redeeming a reset token cannot be brute forced (the token carries 256 bits
    // of entropy), so this is hygiene for an anonymous endpoint rather than a
    // guessing defence — a stricter per-client bucket than the login policy.
    options.AddPolicy("password-reset", httpContext =>
        Caller(httpContext).FixedWindow($"v{settingsVersion()}:", wide, "password-reset", () => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("RateLimiting:PasswordResetPermitLimit", 10),
            Window = TimeSpan.FromSeconds(builder.Configuration.GetValue("RateLimiting:PasswordResetWindowSeconds", 60)),
            QueueLimit = 0
        }));

    // Sending the code an account enters before it binds its first second factor.
    // Every send is an email, so the endpoint is throttled at all, per caller like
    // the login family: its endpoints require a person, and each code goes to that
    // person's own address. What guards a mailbox from a flood is the
    // per-account issuance cap in the handler (Email:MaxOtpRequestsPerWindow), which
    // no number of addresses gets around; this bucket is process hygiene.
    options.AddPolicy("two-factor-email-code", httpContext =>
        Caller(httpContext).FixedWindow($"v{settingsVersion()}:", wide, "two-factor-email-code", () => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("RateLimiting:TwoFactorEmailCodePermitLimit", 20),
            Window = TimeSpan.FromSeconds(builder.Configuration.GetValue("RateLimiting:TwoFactorEmailCodeWindowSeconds", 60)),
            QueueLimit = 0
        }));

    // The machine credential checks (OI-128 PR B): an application's own server validating an API
    // key or a webhook key presented to it, or introspecting a token, with its machine token.
    // Counted per application AND per address once the token validates under the machine scheme
    // and carries the check's scope: ApplicationReadClassificationMiddleware decides that before
    // this runs, as it does for "app-read", under a tag of its own ("mchk"). A request without
    // such a token counts on its address's partition and never reaches an application's.
    //
    // Never on "sub", a user's claim: the old door was a platform user's, so every caller that
    // signed in as the same user shared one budget. Now no other application, and no caller
    // without this application's machine key, can spend this application's budget. Forged keys
    // sent to the application itself still can: each well-formed key the application has not
    // yet seen costs one check here (the SDK coalesces repeats and holds a refusal for 30
    // seconds), so the application rate-limits unauthenticated callers before authentication.
    //
    // Validation itself is cheap again: one row by the key's selector and at most one Argon2id
    // verify, none for an unknown selector. The limit stays because the verify is still the
    // most expensive thing a caller can ask for. Both partitions read the same two settings,
    // whose names and defaults are unchanged. The gateway's per-address "app-read" policy sits
    // in front of these paths (app-route); keep it at or above this limit times the
    // applications behind one address. The name is
    // ApplicationReadClassificationMiddleware.CredentialCheckPolicyName.
    options.AddPolicy("apikey-validate", httpContext =>
        ApplicationReadClassificationMiddleware.Partition(
            httpContext,
            settingsVersion(),
            wide,
            "apikey-validate",
            perApplication: () => new FixedWindowBudget(
                builder.Configuration.GetValue("RateLimiting:ApiKeyValidatePermitLimit", 60),
                builder.Configuration.GetValue("RateLimiting:ApiKeyValidateWindowSeconds", 60)),
            perAddress: () => new FixedWindowBudget(
                builder.Configuration.GetValue("RateLimiting:ApiKeyValidatePermitLimit", 60),
                builder.Configuration.GetValue("RateLimiting:ApiKeyValidateWindowSeconds", 60))));

    // Image upload is the one path that allocates in proportion to the request
    // rather than the response: every in-flight decode holds width*height*4
    // bytes (ImageStorage:MaxMegapixels x 4 MB) on the request thread until the
    // WebP is written. Every other policy here counts requests per window, and
    // a window cannot see simultaneity — the edge "api" policy admits a hundred
    // uploads a minute from one address, and nothing stopped all of them from
    // decoding at once. So this is a CONCURRENCY limiter, not a window, and it
    // is deliberately process-wide (a single partition): the resource it guards
    // is this process's memory, not a client's fair share. The short queue lets
    // a console user who drops three files at once wait a second or two instead
    // of seeing a 429 for the third; a queued request holds a connection, never
    // a bitmap. The version stamp keeps the limit hot: the old limiter finishes
    // its in-flight leases while the new one starts, which briefly allows both
    // budgets together — the accepted cost of not restarting.
    options.AddPolicy("image-upload", httpContext =>
        RateLimitPartition.GetConcurrencyLimiter(
            partitionKey: $"v{settingsVersion()}:image-upload",
            factory: _ => new ConcurrencyLimiterOptions
            {
                PermitLimit = builder.Configuration.GetValue("RateLimiting:ImageUploadConcurrencyLimit", 2),
                QueueLimit = 4,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst
            }));

    // The application directory (OI-194): an application's server reading its users'
    // organizations with their own access tokens, from one address for all of them. Counted
    // per application AND per address once its token validates and carries
    // organizations.read (owner decision D-194-1): ApplicationReadClassificationMiddleware
    // decides that before this runs, by validating the token with the endpoint's own scheme.
    // Per application alone, anyone holding such a token could spend the whole budget from
    // anywhere; keyed on the address too, a holder spends only their own address's share, and
    // two applications behind one address still count apart. A request without such a token
    // counts on a small per-address budget and never reaches an application's. Sized against
    // board views: one view is about three calls (the organization, its members, its
    // invitations), so 300 a minute is a hundred views a minute per application and address.
    // The gateway has an "app-read" route policy in front of this one, per address; keep it at
    // or above this limit times the applications behind one address. The name is
    // ApplicationReadClassificationMiddleware.PolicyName.
    options.AddPolicy("app-read", httpContext =>
        ApplicationReadClassificationMiddleware.Partition(
            httpContext,
            settingsVersion(),
            wide,
            "app-read",
            perApplication: () => new FixedWindowBudget(
                builder.Configuration.GetValue("RateLimiting:AppReadApplicationPermitLimit", 300),
                builder.Configuration.GetValue("RateLimiting:AppReadApplicationWindowSeconds", 60)),
            perAddress: () => new FixedWindowBudget(
                builder.Configuration.GetValue("RateLimiting:AppReadAddressPermitLimit", 60),
                builder.Configuration.GetValue("RateLimiting:AppReadAddressWindowSeconds", 60))));

    // The gateway-exempt public surface: /health, /ready and the three
    // /.well-known discovery documents answer without the gateway token, so
    // they are the one place this process meets anonymous traffic it cannot
    // attribute — under Legacy a direct caller still chooses its forwarded
    // address (OI-332), and a per-client partition here would hand every
    // request a fresh bucket.
    // Hence a SINGLE process-wide partition and a concurrency ceiling rather
    // than a window: the number bounds how many of these requests are in
    // flight at once, which is what shields the thread pool and, behind
    // /ready, the cached single-flight database probe. Sixteen is generous
    // for any real probe cadence (monitors ask every ten to thirty seconds)
    // and is a constant rather than a setting because it sizes this process's
    // own headroom, not tenant demand. Rejections are 429 like every other
    // policy; a monitor that sees one during a flood is seeing the truth.
    // The version stamp is kept even though nothing here is read from settings
    // today: every named policy in this process is stamped, the guard test
    // enforces it, and it costs nothing — if the ceiling ever becomes a
    // setting, the hot-reload path is already in place.
    options.AddPolicy("public-surface", _ =>
        RateLimitPartition.GetConcurrencyLimiter(
            partitionKey: $"v{settingsVersion()}:public-surface",
            factory: _ => new ConcurrencyLimiterOptions
            {
                PermitLimit = 16,
                QueueLimit = 0
            }));

    // The one refusal of this host: the rejection line, the status and the wait. The sign-in
    // allowance's refusals decided after the limiter answer through the same writer
    // (SignInAllowanceResultFilter), so every refusal is the same one (OI-326 B1).
    options.OnRejected = RateLimitRefusal.OnRejected;
});

// OpenAPI (.NET 10 native support)
builder.Services.AddOpenApi("v1", options =>
{
    options.AddDocumentTransformer((document, context, cancellationToken) =>
    {
        document.Info.Title = "Auth API";
        document.Info.Version = "v1";
        document.Info.Description = "Enterprise Authentication System API";
        return Task.CompletedTask;
    });
});

// Health Checks
//   /health -> liveness  (tag "live") : is the process up? No external dependencies, so a
//                                       transient DB/secret outage never triggers a restart.
//   /ready  -> readiness (tag "ready"): can we actually serve auth requests? Database reachable
//                                       AND the JWT signing key is loaded AND the token
//                                       revocation list is loaded (X04). An overdue retention
//                                       sweep reports Degraded, which still answers 200.
builder.Services.AddHealthChecks()
    .AddCheck("self", () => HealthCheckResult.Healthy("Auth API process is running."), tags: ["live"])
    // Cached and single-flight, not the stock SQL Server check: /ready is
    // exempt from the gateway token, so it is where anonymous, unattributable
    // traffic can make this process open pooled connections. The stock check
    // opened one per request, and a burst of free GETs could hold the whole
    // pool for the probe's five-second timeout with sign-in starving behind
    // it. This one asks the database at most once per five seconds and lets
    // every concurrent caller share that answer; the timeout is unchanged.
    .AddTypeActivatedCheck<DatabaseReadinessHealthCheck>(
        "database",
        failureStatus: HealthStatus.Degraded,
        tags: ["ready"],
        args: connectionString)
    .AddTypeActivatedCheck<SigningKeyHealthCheck>(
        "signing-key",
        failureStatus: HealthStatus.Unhealthy,
        tags: ["ready"])
    // Until a load succeeds, a token revoked before this start is accepted again.
    .AddCheck<RevocationRehydrationHealthCheck>(
        "revocation",
        failureStatus: HealthStatus.Unhealthy,
        tags: ["ready"])
    // Degraded, not Unhealthy: an overdue retention sweep does not stop this
    // process from serving sign-in, and Degraded still answers 200.
    .AddCheck<RetentionSweepHealthCheck>(
        "retention-sweep",
        failureStatus: HealthStatus.Degraded,
        tags: ["ready"]);

// CORS - configured per environment (OWASP A02: Security Misconfiguration).
// The policy itself is served by DynamicCorsPolicyProvider from the LIVE
// configuration so saved origin changes apply without a restart; this
// startup check keeps the original production fail-fast.
var startupAllowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
if (startupAllowedOrigins.Length == 0 && !builder.Environment.IsDevelopment())
{
    throw new InvalidOperationException(
        "CORS AllowedOrigins must be explicitly configured in production. " +
        "Set Cors:AllowedOrigins in appsettings.json");
}

builder.Services.AddCors();
builder.Services.AddSingleton<Microsoft.AspNetCore.Cors.Infrastructure.ICorsPolicyProvider, DynamicCorsPolicyProvider>();

// First-party apps: which browser origins may spend the refresh cookie and sign in
// with a password. Reported at boot, at Warning.
FirstPartyOriginsStartupReport.Write(Log.Logger, builder.Configuration);

builder.Services.AddScoped<IFirstPartyOriginResolver>(serviceProvider =>
    FirstPartyOriginResolver.From(serviceProvider.GetRequiredService<IOptionsSnapshot<IdentityProviderSettings>>()));
// Asked in their Order: a real body token first (non-browser clients, migration),
// then the first-party cookie.
builder.Services.AddSingleton<IRefreshCredentialSource, BodyRefreshCredentialSource>();
builder.Services.AddSingleton<IRefreshCredentialSource, FirstPartyCookieCredentialSource>();
builder.Services.AddScoped<RefreshCredentialReader>();

// HSTS - only configure for production (OWASP A02: Security Misconfiguration)
if (!builder.Environment.IsDevelopment())
{
    builder.Services.AddHsts(options =>
    {
        options.MaxAge = TimeSpan.FromDays(365);
        options.IncludeSubDomains = true;
        options.Preload = true;
    });
}

var app = builder.Build();
app.Lifetime.ApplicationStopped.Register(rateLimitWideLayer.Dispose);

// Serilog levels: seed the switches from the effective configuration and
// keep them following configuration changes (system-settings saves reload
// the DB layer, which fires this token).
loggingLevelSwitches.ApplyFrom(app.Configuration);
Microsoft.Extensions.Primitives.ChangeToken.OnChange(
    () => ((IConfiguration)app.Configuration).GetReloadToken(),
    () => loggingLevelSwitches.ApplyFrom(app.Configuration));

// Configure the HTTP request pipeline

// HSTS - add Strict-Transport-Security header in production (OWASP A02)
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

// The scheme the gateway saw, and nothing else (OI-332): the connection's address stays the socket's
// peer, and the client address is read only by IClientAddressResolver, which takes X-Forwarded-For
// with the gateway's proof alone. ForwardedHeadersGuard refuses the framework's own switch at startup.
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedProto
});

// Security headers middleware (OWASP A02: Security Misconfiguration)
app.UseMiddleware<SecurityHeadersMiddleware>();

// RequestPath is rebuilt rather than taken verbatim: the invitation endpoints
// carry a bearer token as a path segment, and the default logger would write it
// into a file production keeps for ninety rolls. See SensitiveRoutePathRedactor
// for why the substitution is narrow rather than wholesale.
app.UseSerilogRequestLogging(options =>
{
    options.GetMessageTemplateProperties = (httpContext, requestPath, elapsedMs, statusCode) =>
    [
        new LogEventProperty("RequestMethod", new ScalarValue(httpContext.Request.Method)),
        new LogEventProperty("RequestPath", new ScalarValue(
            SensitiveRoutePathRedactor.Redact(httpContext, requestPath))),
        new LogEventProperty("StatusCode", new ScalarValue(statusCode)),
        new LogEventProperty("Elapsed", new ScalarValue(elapsedMs)),
    ];
});

// Localization middleware (must be before exception handling to set culture)
app.UseAuthLocalization();

// The error contract (ADR 0001): the exception handler, then the status-code pages that write
// a problem for every empty 4xx/5xx. Ahead of the gateway check, authentication, the rate
// limiter and routing, whose empty 403, 401, 429, 404 and 405 it has to see.
app.UseErrorContract();

// Gateway token validation middleware
app.UseMiddleware<GatewayTokenValidationMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

// Serve uploaded images (profile pictures, logos) from the configured storage directory.
// The directory lives outside the deploy tree; responses get nosniff + caching, and the
// request path is exempted from gateway-token validation (see Gateway:ExemptPaths).
var imageStorageSettings = app.Services.GetRequiredService<IOptions<ImageStorageSettings>>().Value;
var imageStorageRoot = Path.IsPathRooted(imageStorageSettings.PhysicalPath)
    ? imageStorageSettings.PhysicalPath
    : Path.Combine(AppContext.BaseDirectory, imageStorageSettings.PhysicalPath);
Directory.CreateDirectory(imageStorageRoot);

// Write-probe the uploads directory at startup: on IIS/Plesk the app-pool identity often lacks
// write access to a folder outside the deploy tree, which would otherwise only surface as
// failed uploads at runtime. Non-fatal — the rest of the API works without image uploads.
try
{
    var probePath = Path.Combine(imageStorageRoot, $".write-probe-{Guid.NewGuid():N}");
    File.Create(probePath).Dispose();
    File.Delete(probePath);
}
catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
{
    app.Logger.LogError(ex,
        "Image storage directory {Root} is not writable by the process identity; image uploads " +
        "WILL FAIL. Grant the app-pool identity Modify permission on ImageStorage:PhysicalPath.",
        imageStorageRoot);
}

app.UseStaticFiles(UploadsStaticFiles.Options(imageStorageRoot, imageStorageSettings.RequestPath));

app.UseCors();

// OI-326 B3: a browser request that cannot be a legitimate use is refused here, by the one rule the
// gateway runs too. After CORS, so the refusal carries its headers and no preflight reaches it;
// before anything counts, so a refused request takes no sign-in place, no lookup place, no
// assertion-failure reservation and no limiter partition.
app.UseApiBrowserRequestBarrier(imageStorageSettings.RequestPath);

// S20 (PK19): every passkey endpoint answers 404 while passkeys do not run — before
// authentication, so it answers as an address that does not exist.
app.UseMiddleware<PasskeysAvailabilityMiddleware>();
app.UseAuthentication();

// OI-326 PR D: on the five endpoints marked [ReadsRateLimitIdentity], the person a verified rate-limit
// identity cookie names, for the token policy to count on and for the account bar to give the cookie
// back. Decided before the limiter, because its partitioners are synchronous and verifying a signature is
// not; after the barrier, so a refused request costs no verification. It refuses nothing, authenticates
// no one, and reads the cookie nowhere else.
app.UseMiddleware<RateLimitIdentityMiddleware>();

// AFTER UseAuthentication, deliberately. A limiter placed ahead of it sees only
// the anonymous principal, so any policy that partitions on the caller silently
// degrades to its IP fallback — which is what "apikey-validate" did, turning a
// per-caller budget into a shared one and handing a single NAT the power to
// throttle every integration behind it. Still BEFORE UseAuthorization, because a
// request must be throttled before the endpoint runs, and before the blacklist
// check so a revoked token cannot spend an unbounded number of them.
//
// An endpoint anyone may call counts on the client's network whatever the request
// carries (RateLimitSubject, I1), so a token attached to it chooses no bucket; an
// endpoint that requires a person counts on the person this step verified. The one
// exception is the owner's (OI-326 PR D, row 483): on the session endpoints of the token
// policy, a verified rate-limit identity cookie counts its person.
//
// Immediately before it, the token endpoint's classification (OI-178): which
// budget a token request counts in is decided by verifying its client assertion,
// which a synchronous partitioner cannot do.
// The application directory's and the machine credential checks' classification (OI-194,
// OI-128 PR B): which application's budget a request counts in is decided by validating its
// token with the endpoint's own scheme, which UseAuthentication (the platform scheme alone)
// does not do. Only on the endpoints of the "app-read" and "apikey-validate" policies, so it
// never touches a token request, and the token classification below stays immediately before
// the limiter.
//
// First, the sign-in allowance (OI-326 B1): an attempt on an anonymous endpoint of the "login"
// policy takes its place in its network's failure allowance before the limiter, and holds it
// until its response is complete. Only on those endpoints.
app.UseMiddleware<SignInAllowanceMiddleware>();
app.UseMiddleware<PasskeyLookupAllowanceMiddleware>();
app.UseMiddleware<ApplicationReadClassificationMiddleware>();
app.UseMiddleware<TokenClientClassificationMiddleware>();
app.UseRateLimiter();

app.UseMiddleware<JwtBlacklistValidationMiddleware>();
app.UseAuthorization();

// Health check endpoints (detailed JSON breakdown per check).
// Exception messages are included only in Development, or when HealthChecks:ExposeErrorDetails is
// explicitly enabled, because these endpoints are publicly reachable and could leak internal info.
// Read per request so the system-settings toggle applies without a restart.
Task WriteHealthResponse(HttpContext httpContext, HealthReport report)
{
    var exposeHealthErrors = app.Environment.IsDevelopment()
        || app.Configuration.GetValue("HealthChecks:ExposeErrorDetails", false);
    httpContext.Response.ContentType = "application/json; charset=utf-8";
    return httpContext.Response.WriteAsync(HealthCheckJsonFormatter.Serialize(report, exposeHealthErrors));
}

// Both probes carry the public-surface concurrency ceiling (see the policy):
// they are exempt from the gateway token and answer anonymous callers directly.
// Mapped in HealthProbeEndpoints, where the rate-limit classification test builds
// them too (OI-326); this file maps nothing else outside the controllers.
app.MapHealthProbes(WriteHealthResponse);

app.MapControllers();

// Handle command-line arguments for key generation. The HMAC key has no flag: the
// secrets file's generator provisions it (SecretManagement:AutoGenerateKeys), and
// the setting the old flag's output was meant for is gone (S11).
if (args.Contains("--generate-rsa-key"))
{
    var dataProtectionProvider = app.Services.GetRequiredService<IDataProtectionProvider>();
    var (encryptedPrivateKey, publicKeyPem) = KeyGeneratorTool.GenerateEncryptedRsaKey(dataProtectionProvider);

    Console.WriteLine();
    Console.WriteLine("=== RSA Key Pair Generated Successfully ===");
    Console.WriteLine();
    Console.WriteLine("Add this to your appsettings.json under the \"Jwt\" section:");
    Console.WriteLine();
    Console.WriteLine($"  \"PrivateKeyEncrypted\": \"{encryptedPrivateKey}\"");
    Console.WriteLine();
    Console.WriteLine("Public Key (for external token validation):");
    Console.WriteLine(publicKeyPem);
    Console.WriteLine("IMPORTANT: The private key is encrypted using Windows DPAPI.");
    Console.WriteLine("It can only be decrypted on this machine (or machines sharing the Data Protection key ring).");
    Console.WriteLine();

    return;
}

try
{
    Log.Information("Starting Auth API...");
    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Auth API terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
