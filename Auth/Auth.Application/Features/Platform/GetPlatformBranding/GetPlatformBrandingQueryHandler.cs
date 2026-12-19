using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.LoginDesigns.Common;
using Auth.Application.Features.Passkeys.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Options;

namespace Auth.Application.Features.Platform.GetPlatformBranding;

/// <summary>
/// Handler for the public platform branding query. Falls back to the default
/// branding when the settings row has not been seeded yet. Also carries the public
/// sign-in options the sign-in page acts on (OI-215), read from the effective
/// settings: what they say, and nothing about any account.
/// </summary>
public class GetPlatformBrandingQueryHandler : IRequestHandler<GetPlatformBrandingQuery, ErrorOr<PlatformBrandingDto>>
{
    private readonly IPlatformSettingsRepository _platformSettingsRepository;
    private readonly IImageUrlComposer _imageUrlComposer;
    private readonly IdentityProviderSettings _idpSettings;
    private readonly RegistrationSettings _registrationSettings;
    private readonly EmailSettings _emailSettings;
    private readonly PasskeySettings _passkeySettings;
    private readonly PasskeyRpIdAtStartup _passkeyRpId;
    private readonly EffectiveLoginDesign _loginDesign;
    private readonly RiskSettings _riskSettings;

    public GetPlatformBrandingQueryHandler(
        IPlatformSettingsRepository platformSettingsRepository,
        IImageUrlComposer imageUrlComposer,
        IOptionsSnapshot<IdentityProviderSettings> idpSettings,
        IOptionsSnapshot<RegistrationSettings> registrationSettings,
        IOptionsSnapshot<EmailSettings> emailSettings,
        IOptionsSnapshot<PasskeySettings> passkeySettings,
        PasskeyRpIdAtStartup passkeyRpId,
        EffectiveLoginDesign loginDesign,
        IOptionsSnapshot<RiskSettings> riskSettings)
    {
        _loginDesign = loginDesign;
        _riskSettings = riskSettings.Value;
        _platformSettingsRepository = platformSettingsRepository;
        _imageUrlComposer = imageUrlComposer;
        _idpSettings = idpSettings.Value;
        _registrationSettings = registrationSettings.Value;
        _emailSettings = emailSettings.Value;
        _passkeySettings = passkeySettings.Value;
        _passkeyRpId = passkeyRpId;
    }

    public async Task<ErrorOr<PlatformBrandingDto>> Handle(GetPlatformBrandingQuery request, CancellationToken cancellationToken)
    {
        var settings = await _platformSettingsRepository.GetAsync(cancellationToken)
            ?? PlatformSettings.CreateDefault();

        // The effective switches: the password one is honoured only while email is on
        // (SignUpRequirements), and the code is primary exactly when a new account
        // signs up without a password (D-215-6 (a)).
        var signUp = SignUpRequirements.From(_registrationSettings, _emailSettings);

        return new PlatformBrandingDto
        {
            PlatformName = settings.PlatformName,
            LogoUrl = _imageUrlComposer.Compose(settings.LogoUrl),
            LogoUrlDark = _imageUrlComposer.Compose(settings.LogoUrlDark),
            FaviconUrl = _imageUrlComposer.Compose(settings.FaviconUrl),
            LogoHeightPx = settings.LogoHeight?.Px,
            Theme = PlatformThemeDto.From(settings.Theme),
            Fonts = PlatformFontsDto.From(settings, _imageUrlComposer),
            HiddenLanguages = settings.HiddenLanguages.Codes,
            StaySignedInOffered = _idpSettings.StaySignedInOffered,
            CodeSignInOffered = _emailSettings.Enabled,
            // OI-280 (D6, refined by REVIEW 159 F3): the settings part of the passkey routes' own
            // check: the switch, the RP ID the process runs with (a new one waits for a restart),
            // and the first-party origins it must cover. Read per request, from settings only: no
            // database read for a hint. The schema and another RP ID's live passkeys need the
            // database, and stay the routes' 404 gate's.
            PasskeySignInOffered = PasskeyConfiguration.Assess(
                _passkeySettings.Enabled,
                _passkeyRpId.Value,
                _idpSettings.FirstPartySpaOrigins,
                schemaPresent: true).IsAvailable,
            PrimaryMethod = signUp.PasswordRequired ? SignInMethods.Password : SignInMethods.Code,
            SelfRegistrationOpen = _registrationSettings.AllowSelfRegistration,
            PasswordAtSignUp = signUp.PasswordRequired,
            NameAtSignUp = signUp.NameRequired,
            LoginPanelShown = settings.LoginPanelShown,
            LoginDesign = LoginDesignRefDto.FromOrNull(await _loginDesign.ForAsync(null, cancellationToken)),
            // DB-IP's licence asks for its link on the pages that use the data, and nothing is
            // looked up without a folder: the line follows the folder, read from settings only.
            IpDataAttributionShown = _riskSettings.IpDataFolderConfigured
        };
    }
}
