using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using AppEntity = Auth.Domain.Entities.Application;

namespace Auth.Application.Features.LoginDesigns.Common;

/// <summary>
/// The one place that decides which design a sign-in page shows: none for an application that
/// hides the panel (<see cref="AppEntity.LoginPanelShown"/>), else the application's active
/// design, else the platform's active design while the platform shows the panel
/// (<see cref="PlatformSettings.LoginPanelShown"/>), else none. The branding payloads and the
/// public render both ask it, so they can never disagree.
/// </summary>
public sealed class EffectiveLoginDesign
{
    private readonly ILoginDesignRepository _designs;
    private readonly IPlatformSettingsRepository _platformSettings;

    public EffectiveLoginDesign(ILoginDesignRepository designs, IPlatformSettingsRepository platformSettings)
    {
        _designs = designs;
        _platformSettings = platformSettings;
    }

    /// <summary>The design shown on a page of <paramref name="application"/> (null: the platform's own pages).</summary>
    public async Task<LoginDesign?> ForAsync(AppEntity? application, CancellationToken cancellationToken)
    {
        if (application is not null)
        {
            // Before any design is read: without a panel nothing shows, the application's own
            // active design included. It stays active, and shows again with the panel.
            if (!application.LoginPanelShown)
            {
                return null;
            }

            if (await _designs.GetActiveAsync(application.Id, cancellationToken) is { } own)
            {
                return own;
            }
        }

        // A hidden panel offers nothing in the platform's name: no page has a panel to fill.
        var settings = await _platformSettings.GetAsync(cancellationToken);
        if (settings is { LoginPanelShown: false })
        {
            return null;
        }

        return await _designs.GetActiveAsync(null, cancellationToken);
    }
}
