using System.Globalization;
using System.Text.Json;
using Auth.Application.Common.BotDefense;
using Auth.Application.Configuration;
using Auth.Application.Features.Passkeys.Common;
using Auth.Application.SystemSettings;
using Auth.Domain.Errors;
using ErrorOr;

namespace Auth.Application.Features.SystemSettings.Common;

/// <summary>
/// Validates a single override value against its field definition, plus the
/// per-section cross-field rules. Every rule here deliberately mirrors (or
/// is stricter than) the corresponding startup fail-fast so a stored
/// override can never brick a restart.
/// </summary>
internal static class SystemSettingsValueValidator
{
    /// <summary>
    /// Validates one field value; appends errors instead of throwing so a
    /// save reports every problem at once.
    /// </summary>
    public static void ValidateValue(
        SettingFieldDefinition field,
        JsonElement value,
        List<Error> errors)
    {
        switch (field.Kind)
        {
            case SettingKind.Bool:
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    errors.Add(SystemSettingsErrors.InvalidFieldValue(field.Path, "expected true or false."));
                }

                break;

            case SettingKind.Int:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var number))
                {
                    errors.Add(SystemSettingsErrors.InvalidFieldValue(field.Path, "expected a whole number."));
                    break;
                }

                if (field.Min is { } min && number < min)
                {
                    errors.Add(SystemSettingsErrors.InvalidFieldValue(field.Path, $"must be at least {min}."));
                }

                if (field.Max is { } max && number > max)
                {
                    errors.Add(SystemSettingsErrors.InvalidFieldValue(field.Path, $"must be at most {max}."));
                }

                break;

            case SettingKind.Enum:
                var text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                if (text is null || field.AllowedValues is null ||
                    !field.AllowedValues.Contains(text, StringComparer.Ordinal))
                {
                    var allowed = field.AllowedValues is null ? string.Empty : string.Join(", ", field.AllowedValues);
                    errors.Add(SystemSettingsErrors.InvalidFieldValue(field.Path, $"expected one of: {allowed}."));
                }

                break;

            case SettingKind.StringArray:
                if (value.ValueKind != JsonValueKind.Array)
                {
                    errors.Add(SystemSettingsErrors.InvalidFieldValue(field.Path, "expected an array of strings."));
                    break;
                }

                foreach (var item in value.EnumerateArray())
                {
                    // Blank entries are forbidden by contract: the provider
                    // uses empty strings as array-shrink tombstones, and an
                    // empty ExemptPaths entry would exempt every request.
                    if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                    {
                        errors.Add(SystemSettingsErrors.InvalidFieldValue(field.Path, "array entries must be non-empty strings."));
                        break;
                    }
                }

                break;

            default:
                if (value.ValueKind != JsonValueKind.String)
                {
                    errors.Add(SystemSettingsErrors.InvalidFieldValue(field.Path, "expected a string."));
                }

                break;
        }
    }

    /// <summary>
    /// Cross-field / semantic rules per section. Rules that depend on values
    /// NOT in the payload (e.g. Email:Enabled saved earlier) resolve them via
    /// <paramref name="effectiveValue"/>, so the RESULTING configuration is
    /// validated — mirroring the corresponding startup fail-fasts.
    /// </summary>
    /// <param name="requestOrigin">
    /// The browser Origin of the page making the save, when there is one. A save
    /// may not leave that page outside a filled first-party list: it would lock
    /// the saving console out of password sign-in, with no page left to undo it.
    /// </param>
    /// <param name="baselineValue">
    /// The value a field falls back to when the payload omits it: every layer but
    /// the database (a save replaces the section's whole override row). When given,
    /// the IdentityProvider rule judges the list and the switch as they will be
    /// AFTER the save, while <paramref name="effectiveValue"/> stays the value now.
    /// Null means the two are the same source (the reset path).
    /// </param>
    /// <param name="liveValue">
    /// The running value of a key in ANOTHER section, which a save or reset of this
    /// one leaves as it is. Null means <paramref name="effectiveValue"/>, which is
    /// the running configuration on the save path; the reset path, whose
    /// <paramref name="effectiveValue"/> is the baseline, passes it.
    /// </param>
    /// <param name="isProduction">
    /// Whether the process runs in Production, where some values are refused that every
    /// other environment accepts (S13: Cloudflare's testing sitekeys).
    /// </param>
    public static void ValidateSectionRules(
        SettingSectionDefinition section,
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        List<Error> errors,
        Func<string, string?> effectiveValue,
        string? requestOrigin = null,
        Func<string, string?>? baselineValue = null,
        Func<string, string?>? liveValue = null,
        bool isProduction = false)
    {
        switch (section.Key)
        {
            case "BotDefense":
                ValidateBotDefense(values, section, errors, baselineValue ?? effectiveValue, liveValue ?? effectiveValue, isProduction);
                break;

            case "Jwt":
                RequireAbsoluteUrl(values, "Issuer", allowEmpty: false, errors);
                RequireAbsoluteUrl(values, "Audience", allowEmpty: false, errors);
                ValidateIdleLimitAgainstAccessTokenLifetime(
                    values, section, errors, baselineValue ?? effectiveValue, liveValue ?? effectiveValue);
                break;

            case "Gateway":
                ForEachArrayEntry(values, "ExemptPaths", errors, (entry, path) =>
                {
                    if (!entry.StartsWith('/'))
                    {
                        return $"'{entry}' must start with '/'.";
                    }

                    // The middleware prefix-matches any entry ending in '/', so a
                    // bare "/" matches every request path and exempts the whole
                    // API from gateway-token validation — an authentication
                    // bypass disguised as one keystroke.
                    if (entry.Trim() == "/")
                    {
                        return "'/' would exempt every path from gateway validation; list the specific prefixes instead.";
                    }

                    // The same bypass for the API's own endpoints (OI-332 PR 2, TS5), matched as the
                    // middleware matches: ignoring case, and with or without a trailing slash.
                    return GatewaySettings.ExemptsApiPaths(entry)
                        ? $"'{entry}' would exempt paths under /api/ from gateway validation; exempt only paths outside /api/, such as /health."
                        : null;
                });
                break;

            case "IdentityProvider":
                // AccountsBaseUrl has no empty-value fallback in its consumer
                // (unlike PublicBaseUrl, where empty means "derive from the
                // request"): an empty value builds a relative authorize redirect
                // and breaks universal login without any error.
                RequireAbsoluteUrl(values, "AccountsBaseUrl", allowEmpty: false, errors);
                RequireAbsoluteUrl(values, "PublicBaseUrl", allowEmpty: true, errors);
                ValidateFirstPartySpaOrigins(values, section, errors, effectiveValue, baselineValue ?? effectiveValue, requestOrigin);
                RefuseRateLimitIdentityCookieName(values, errors);
                ForEachArrayEntry(values, "AppRedirectUris", errors, (entry, _) =>
                    Uri.IsWellFormedUriString(entry.Trim(), UriKind.Absolute)
                        ? null
                        : $"'{entry}' must be an absolute URL, exactly as the application registered it.");
                ValidateIdleLimitAgainstAccessTokenLifetime(
                    values, section, errors, baselineValue ?? effectiveValue, liveValue ?? effectiveValue);
                break;

            case "Password":
                ValidateLockThresholds(values, section, errors, baselineValue ?? effectiveValue);
                break;

            case "Risk":
                ValidateBaselineWithinRetention(values, section, errors, liveValue ?? effectiveValue);
                break;

            case "DataRetention":
                // PolicyVersion is stamped onto every deletion request and
                // tombstone, where the column is NVARCHAR(20) NOT NULL
                // (AccountDeletionRequests.sql:11, AccountDeletionTombstones.sql:7).
                // Without this the console accepts a longer string and the
                // failure surfaces much later, as a truncation error the first
                // time a user asks to delete their account.
                RequireMaxLength(values, "PolicyVersion", 20, errors);
                ValidateRetentionCoversBaseline(values, section, errors, liveValue ?? effectiveValue);
                break;

            case "Email":
                // Mirror of the Email options ValidateOnStart rule: sending
                // enabled with a relative FrontendBaseUrl would abort the
                // next boot, so the resulting combination is checked here
                // (payload value first, currently effective value otherwise).
                var enabledText = PayloadOrEffective(values, section, "Enabled", effectiveValue);
                var frontendBaseUrl = PayloadOrEffective(values, section, "FrontendBaseUrl", effectiveValue);
                if (bool.TryParse(enabledText, out var emailEnabled) && emailEnabled &&
                    !Uri.IsWellFormedUriString(frontendBaseUrl, UriKind.Absolute))
                {
                    errors.Add(SystemSettingsErrors.InvalidFieldValue(
                        "FrontendBaseUrl", "must be an absolute URL while email sending is enabled."));
                }

                ValidatePasswordlessSignUpHasEmail(values, section, errors, baselineValue ?? effectiveValue, liveValue ?? effectiveValue);
                break;

            case "Registration":
                ValidatePasswordlessSignUpHasEmail(values, section, errors, baselineValue ?? effectiveValue, liveValue ?? effectiveValue);
                break;

            case "Cors":
                foreach (var (path, value) in values)
                {
                    if (!path.Equals("AllowedOrigins", StringComparison.OrdinalIgnoreCase) ||
                        value.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    // An empty override would tombstone every file origin
                    // and cut the console off — mirrors the production
                    // startup fail-fast on empty CORS origins.
                    if (value.GetArrayLength() == 0)
                    {
                        errors.Add(SystemSettingsErrors.InvalidFieldValue(path, "must contain at least one origin."));
                    }

                    foreach (var item in value.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } origin)
                        {
                            continue;
                        }

                        if (origin.Contains('*'))
                        {
                            errors.Add(SystemSettingsErrors.InvalidFieldValue(path, "wildcard origins are not allowed with credentials."));
                        }
                        else if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
                                 (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                                 uri.AbsolutePath != "/" || origin.EndsWith('/') ||
                                 !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                        {
                            errors.Add(SystemSettingsErrors.InvalidFieldValue(
                                path, $"'{origin}' must be a bare http(s) origin without path or trailing slash."));
                        }
                    }
                }

                // The first-party apps renew their session with a cookie on a
                // credentialed cross-origin fetch. Without credentials the browser
                // neither sends nor stores it, and every console and accounts
                // session would end at its first refresh.
                if (bool.TryParse(PayloadOrEffective(values, section, "AllowCredentials", effectiveValue), out var allowCredentials) &&
                    !allowCredentials &&
                    EffectiveArray(effectiveValue, FirstPartySpaOriginsKey).Count > 0)
                {
                    errors.Add(SystemSettingsErrors.InvalidFieldValue(
                        "AllowCredentials",
                        "must stay true while IdentityProvider:FirstPartySpaOrigins lists an origin: " +
                        "their refresh cookie only travels on credentialed requests."));
                }

                break;

            case "ImageStorage":
                var malformedPublicBaseUrl = false;
                foreach (var (path, value) in values)
                {
                    if (path.Equals("PublicBaseUrl", StringComparison.OrdinalIgnoreCase) &&
                        value.ValueKind == JsonValueKind.String &&
                        value.GetString() is { } publicBase &&
                        !publicBase.StartsWith('/') &&
                        !Uri.IsWellFormedUriString(publicBase, UriKind.Absolute))
                    {
                        errors.Add(SystemSettingsErrors.InvalidFieldValue(
                            path, "must be an absolute URL or a rooted path starting with '/'."));
                        malformedPublicBaseUrl = true;
                    }
                }

                // An image URL is composed as PublicBaseUrl + '/' + key and is
                // served by the static-files middleware mounted at RequestPath,
                // so the base's path has to end with the serving path or every
                // image 404s. Both halves are resolved as they WILL be after
                // this save: changing them together is the supported way to
                // move the path, changing one alone is the mistake. RequestPath
                // only takes effect on restart, but the pair still has to be
                // consistent when it does.
                if (!malformedPublicBaseUrl)
                {
                    ValidateImageUrlPairing(values, section, errors, effectiveValue);
                }

                ForEachArrayEntry(values, "AllowedContentTypes", errors, (entry, path) =>
                    entry.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                        ? null
                        : $"'{entry}' must be an image/* content type.");
                break;

            case "GatewayRateLimiting":
                ValidateGatewayRateCeiling(values, section, errors, effectiveValue);
                break;

            case PasskeySettings.SectionName:
                ValidatePasskeyRpId(values, section, errors, baselineValue ?? effectiveValue, liveValue ?? effectiveValue);
                break;
        }
    }

    /// <summary>
    /// The RP ID a save or a reset of the Passkeys section leaves (payload first, then what an
    /// omitted field falls back to), and the one configured now, both normalized as every reader
    /// compares them (S20 PR C, T-C9). Equal when the change leaves the RP ID as it is.
    /// </summary>
    /// <param name="values">The payload (empty for a reset).</param>
    /// <param name="section">The Passkeys section.</param>
    /// <param name="afterChange">What an omitted field reads once the change is made.</param>
    /// <param name="now">The running configuration.</param>
    internal static (string After, string Now) PasskeyRpIds(
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        SettingSectionDefinition section,
        Func<string, string?> afterChange,
        Func<string, string?> now)
    {
        const string field = nameof(PasskeySettings.RpId);
        return (
            PasskeyRpIdAtStartup.Normalize(PayloadOrEffective(values, section, field, afterChange)),
            PasskeyRpIdAtStartup.Normalize(now(section.FullKey(field))));
    }

    /// <summary>
    /// PK2 for a change of <c>Passkeys:RpId</c>: the new value is empty (passkeys cannot run), or
    /// a host name — <c>localhost</c>, or a domain — that covers the host of every first-party
    /// origin as it runs now (<c>IdentityProvider:FirstPartySpaOrigins</c>), as a browser requires
    /// (WebAuthn L3 §5.1.3). Judged only when the change moves the RP ID: a console save that
    /// switches <c>Enabled</c> off, or leaves the RP ID as it is, is never refused for it, since
    /// the console sends every field that differs from the file, an RP ID held in the row
    /// included. So passkeys can always be switched off from the console. A hand-made save that
    /// omits an RP ID held in the row moves it to the file's value, and is judged as a move. A
    /// later change of the origins that the RP ID does not cover is not refused here: the posture
    /// switches passkeys off and says why (T-C9).
    /// </summary>
    private static void ValidatePasskeyRpId(
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        SettingSectionDefinition section,
        List<Error> errors,
        Func<string, string?> afterChange,
        Func<string, string?> now)
    {
        var (after, current) = PasskeyRpIds(values, section, afterChange, now);
        if (after == current)
        {
            return;
        }

        foreach (var problem in PasskeyConfiguration.RpIdProblems(after, EffectiveArray(now, FirstPartySpaOriginsKey)))
        {
            errors.Add(SystemSettingsErrors.InvalidFieldValue(nameof(PasskeySettings.RpId), problem));
        }
    }

    /// <summary>
    /// The gateway's per-route policies, each as its (permit, window) pair. Not the token
    /// requests that carry a client assertion (OI-178): the global limiter does not count them,
    /// so it is no ceiling on their pair.
    /// </summary>
    private static readonly (string Permit, string Window)[] GatewayRatePolicies =
    [
        ("AuthPermitLimit", "AuthWindowSeconds"),
        ("RegisterPermitLimit", "RegisterWindowSeconds"),
        ("ApiPermitLimit", "ApiWindowSeconds"),
        ("AdminPermitLimit", "AdminWindowSeconds"),
        ("RegistrationFollowupPermitLimit", "RegistrationFollowupWindowSeconds"),
        ("TokenPermitLimit", "TokenWindowSeconds"),
        // The application directory's route (OI-194): counted by the global limiter like the rest.
        ("AppReadPermitLimit", "AppReadWindowSeconds"),
        // The passkey lookup's route (OI-280): counted by the global limiter like the rest.
        ("PasskeyLookupPermitLimit", "PasskeyLookupWindowSeconds")
    ];

    /// <summary>
    /// Refuses a gateway save whose global bucket is slower than one of the
    /// per-route policies it sits above.
    /// <para>
    /// Every request passes the global limiter before its route policy, so the
    /// lower of the two is what a client actually gets. Without this rule an
    /// administrator can raise ApiPermitLimit to 2000, watch it save, and be
    /// throttled at the unchanged global 1000 — a control that reports success
    /// and does nothing, which is the exact failure the registry pruned the
    /// dead throttle fields to avoid.
    /// </para>
    /// </summary>
    private static void ValidateGatewayRateCeiling(
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        SettingSectionDefinition section,
        List<Error> errors,
        Func<string, string?> effectiveValue)
    {
        // Rates, not raw permits: the windows are independently editable, so
        // 100/60s and 100/3600s are not the same ceiling.
        double? Rate(string permitField, string windowField)
        {
            if (TryReadLong(permitField) is not { } permits ||
                TryReadLong(windowField) is not { } seconds ||
                seconds <= 0)
            {
                return null;
            }

            return (double)permits / seconds;
        }

        long? TryReadLong(string fieldPath) =>
            long.TryParse(
                PayloadOrEffective(values, section, fieldPath, effectiveValue),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsed)
                ? parsed
                : null;

        // An unreadable value is already reported by the per-field validation;
        // pairing stays silent rather than adding a second, vaguer error.
        if (Rate("GlobalPermitLimit", "GlobalWindowSeconds") is not { } globalRate)
        {
            return;
        }

        var outrunning = GatewayRatePolicies
            .Select(policy => (policy.Permit, Rate: Rate(policy.Permit, policy.Window)))
            .Where(policy => policy.Rate is { } rate && rate > globalRate)
            .ToList();

        if (outrunning.Count == 0)
        {
            return;
        }

        // Report on a field this save actually touched: naming the global
        // ceiling to an administrator who was raising a route policy points
        // them at a control they did not open.
        var editsGlobal = ContainsField(values, "GlobalPermitLimit")
                       || ContainsField(values, "GlobalWindowSeconds");

        if (editsGlobal)
        {
            // Lowering the ceiling can undercut every policy at once, but
            // that is one mistake, not three. Name the fastest — clear it and
            // the rest clear with it.
            var fastest = outrunning.MaxBy(policy => policy.Rate)!.Permit;

            errors.Add(SystemSettingsErrors.InvalidFieldValue(
                "GlobalPermitLimit",
                $"the global bucket would allow fewer requests per second than {fastest}, and every " +
                "request passes the global limiter first, so the lower ceiling is the one clients hit. " +
                "Raise the global limit, or lower the policies above it."));
            return;
        }

        foreach (var (permitField, _) in outrunning)
        {
            errors.Add(SystemSettingsErrors.InvalidFieldValue(
                permitField,
                "the global bucket would allow fewer requests per second than this, and every request " +
                "passes the global limiter first, so the lower ceiling is the one clients hit. " +
                "Raise the global limit or lower this one."));
        }
    }

    /// <summary>
    /// Rejects an ImageStorage save whose resulting PublicBaseUrl does not end
    /// with the resulting RequestPath. The error is reported on whichever of
    /// the two fields the payload actually carries, so the console flags a
    /// field the admin just edited.
    /// </summary>
    private static void ValidateImageUrlPairing(
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        SettingSectionDefinition section,
        List<Error> errors,
        Func<string, string?> effectiveValue)
    {
        var editsPublicBaseUrl = ContainsField(values, "PublicBaseUrl");
        if (!editsPublicBaseUrl && !ContainsField(values, "RequestPath"))
        {
            return;
        }

        var publicBaseUrl = PayloadOrEffective(values, section, "PublicBaseUrl", effectiveValue);
        var requestPath = PayloadOrEffective(values, section, "RequestPath", effectiveValue);

        // Nothing to pair until both halves exist; each has its own rule.
        if (string.IsNullOrWhiteSpace(publicBaseUrl) || string.IsNullOrWhiteSpace(requestPath))
        {
            return;
        }

        // A request path of "/" serves from the root and has no segment to
        // pair against (and never reaches here: the middleware rejects it).
        var servingSegments = requestPath.Trim('/');
        if (servingSegments.Length == 0)
        {
            return;
        }

        var servingPath = $"/{servingSegments}";
        if (PathOf(publicBaseUrl) is not { } basePath ||
            basePath.EndsWith(servingPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        errors.Add(SystemSettingsErrors.InvalidFieldValue(
            editsPublicBaseUrl ? "PublicBaseUrl" : "RequestPath",
            $"'{publicBaseUrl}' must end with the serving path '{servingPath}': image URLs are " +
            "composed as PublicBaseUrl + '/' + file name and are served under RequestPath, so a " +
            "mismatched pair returns 404 for every image. Change both fields together to move the path."));
    }

    /// <summary>
    /// Path portion of an absolute URL or of a rooted path, without its
    /// trailing slash. Null when the value is neither — a shape the caller has
    /// already reported, so pairing stays silent about it.
    /// </summary>
    private static string? PathOf(string publicBaseUrl)
    {
        if (Uri.TryCreate(publicBaseUrl, UriKind.Absolute, out var absolute))
        {
            return absolute.AbsolutePath.TrimEnd('/');
        }

        return publicBaseUrl.StartsWith('/') ? publicBaseUrl.TrimEnd('/') : null;
    }

    private static bool ContainsField(
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        string fieldPath)
    {
        foreach (var (path, _) in values)
        {
            if (path.Equals(fieldPath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void RequireAbsoluteUrl(
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        string fieldPath,
        bool allowEmpty,
        List<Error> errors)
    {
        foreach (var (path, value) in values)
        {
            if (!path.Equals(fieldPath, StringComparison.OrdinalIgnoreCase) ||
                value.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var text = value.GetString();
            if (allowEmpty && string.IsNullOrEmpty(text))
            {
                continue;
            }

            if (!Uri.IsWellFormedUriString(text, UriKind.Absolute))
            {
                errors.Add(SystemSettingsErrors.InvalidFieldValue(path, "must be an absolute URL (e.g. https://auth.example.com)."));
            }
        }
    }

    /// <summary>
    /// Refuses the rate-limit identity cookie's name for the IdP session cookie, in any case (review of #231,
    /// R2-4; <see cref="IdentityProviderSettings.IsRateLimitIdentityCookieName"/>). The startup check refuses the
    /// same from a file.
    /// </summary>
    private static void RefuseRateLimitIdentityCookieName(
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        List<Error> errors)
    {
        foreach (var (path, value) in values)
        {
            if (path.Equals(nameof(IdentityProviderSettings.IdpSessionCookieName), StringComparison.OrdinalIgnoreCase)
                && value.ValueKind == JsonValueKind.String
                && IdentityProviderSettings.IsRateLimitIdentityCookieName(value.GetString()))
            {
                errors.Add(SystemSettingsErrors.InvalidFieldValue(
                    path, $"must not be '{IdentityProviderSettings.RateLimitIdentityCookieName}' in any case: that is the rate-limit identity cookie's name."));
            }
        }
    }

    /// <summary>
    /// Refuses a string longer than the storage column that will hold it. The
    /// registry's Min/Max only describe numbers, so a string field whose value
    /// ends up in a fixed-width column needs its ceiling stated here.
    /// </summary>
    private static void RequireMaxLength(
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        string fieldPath,
        int maxLength,
        List<Error> errors)
    {
        foreach (var (path, value) in values)
        {
            if (!path.Equals(fieldPath, StringComparison.OrdinalIgnoreCase) ||
                value.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            if (value.GetString() is { } text && text.Length > maxLength)
            {
                errors.Add(SystemSettingsErrors.InvalidFieldValue(
                    path, $"must be at most {maxLength} characters."));
            }
        }
    }

    private static void ForEachArrayEntry(
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        string fieldPath,
        List<Error> errors,
        Func<string, string, string?> rule)
    {
        foreach (var (path, value) in values)
        {
            if (!path.Equals(fieldPath, StringComparison.OrdinalIgnoreCase) ||
                value.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String &&
                    item.GetString() is { } entry &&
                    !string.IsNullOrWhiteSpace(entry) &&
                    rule(entry, path) is { } message)
                {
                    errors.Add(SystemSettingsErrors.InvalidFieldValue(path, message));
                }
            }
        }
    }

    private const string FirstPartySpaOriginsKey = "IdentityProvider:FirstPartySpaOrigins";

    /// <summary>
    /// The IdentityProvider rules for the first-party origin list, checked on the
    /// configuration as it WILL be after this save: a field the payload carries
    /// takes the payload's value, an omitted one the baseline (the save replaces
    /// the whole override row). Each rule keeps the refresh cookie from being
    /// switched on in a state where it cannot work, from being switched off
    /// silently, or from being handed to a page that is not one of the platform's
    /// own apps:
    /// <list type="bullet">
    /// <item>switching the cookie delivery on needs at least one listed origin;</item>
    /// <item>emptying a list that is filled today while the delivery stays on is
    /// refused: the cookie would stop without anyone having turned it off;</item>
    /// <item>each entry is a bare https origin (the cookie is <c>__Host-</c>, so https only);</item>
    /// <item>a filled list includes the accounts app, whose logout page calls end-session;</item>
    /// <item>each entry is a CORS origin and CORS allows credentials, or the browser
    /// never sends the cookie.</item>
    /// </list>
    /// </summary>
    private static void ValidateFirstPartySpaOrigins(
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        SettingSectionDefinition section,
        List<Error> errors,
        Func<string, string?> effectiveValue,
        Func<string, string?> afterSaveFallback,
        string? requestOrigin)
    {
        const string field = "FirstPartySpaOrigins";
        const string switchField = "SpaRefreshCookieEnabled";
        var origins = PayloadArrayOrEffective(values, section, field, afterSaveFallback);
        var listedNow = EffectiveArray(effectiveValue, section.FullKey(field)).Count > 0;
        var payloadEnables =
            bool.TryParse(PayloadOrEffective(values, section, switchField, _ => null), out var enable) && enable;

        // A key absent from every layer runs with the class default.
        var enabledAfterSave =
            bool.TryParse(PayloadOrEffective(values, section, switchField, afterSaveFallback), out var parsed)
                ? parsed
                : new IdentityProviderSettings().SpaRefreshCookieEnabled;

        // On with an empty list is the shipped, inert state, so it is refused only
        // when this save CAUSES it: the payload switches the delivery on, or a list
        // that is filled today ends up empty while the switch stays on. Neither
        // touches a deployment that has not listed its apps yet.
        if (enabledAfterSave && origins.Count == 0)
        {
            if (payloadEnables)
            {
                errors.Add(SystemSettingsErrors.InvalidFieldValue(
                    switchField, "needs at least one origin in FirstPartySpaOrigins."));
            }
            else if (listedNow)
            {
                errors.Add(SystemSettingsErrors.InvalidFieldValue(
                    field, "emptying the list while SpaRefreshCookieEnabled stays on would silently stop the " +
                           "refresh cookie; to stop delivering it on purpose, turn SpaRefreshCookieEnabled off in the same save."));
            }
        }

        if (origins.Count == 0)
        {
            return;
        }

        var wellFormed = true;
        foreach (var origin in origins.Where(origin => !IsBareHttpsOrigin(origin)))
        {
            errors.Add(SystemSettingsErrors.InvalidFieldValue(
                field, $"'{origin}' must be a bare https origin without path or trailing slash."));
            wellFormed = false;
        }

        if (!wellFormed)
        {
            return;
        }

        if (Uri.TryCreate(PayloadOrEffective(values, section, "AccountsBaseUrl", effectiveValue), UriKind.Absolute, out var accounts))
        {
            var accountsOrigin = accounts.GetLeftPart(UriPartial.Authority);
            if (!origins.Contains(accountsOrigin, StringComparer.OrdinalIgnoreCase))
            {
                errors.Add(SystemSettingsErrors.InvalidFieldValue(
                    field, $"must include the accounts app origin '{accountsOrigin}' (IdentityProvider:AccountsBaseUrl)."));
            }
        }

        // A filled list is the only set of browser pages allowed to sign in with a
        // password. The page saving it must stay in it, or the save locks its own
        // app out, and no page is left from which to undo it.
        if (!string.IsNullOrWhiteSpace(requestOrigin) &&
            !origins.Contains(requestOrigin.Trim().TrimEnd('/'), StringComparer.OrdinalIgnoreCase))
        {
            errors.Add(SystemSettingsErrors.InvalidFieldValue(
                field, $"must include '{requestOrigin.Trim()}', the origin of the page making this change: without it, " +
                       "that page could no longer sign in with a password to undo it."));
        }

        var corsOrigins = EffectiveArray(effectiveValue, "Cors:AllowedOrigins")
            .Select(origin => origin.TrimEnd('/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var origin in origins.Where(origin => !corsOrigins.Contains(origin)))
        {
            errors.Add(SystemSettingsErrors.InvalidFieldValue(
                field, $"'{origin}' must also be listed in Cors:AllowedOrigins."));
        }

        if (!bool.TryParse(effectiveValue("Cors:AllowCredentials"), out var allowCredentials) || !allowCredentials)
        {
            errors.Add(SystemSettingsErrors.InvalidFieldValue(
                field, "needs Cors:AllowCredentials to be true: the refresh cookie only travels on credentialed requests."));
        }
    }

    private static bool IsBareHttpsOrigin(string origin) =>
        !origin.Contains('*') &&
        Uri.TryCreate(origin, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps &&
        uri.AbsolutePath == "/" && !origin.EndsWith('/') &&
        string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
        string.IsNullOrEmpty(uri.UserInfo) &&
        // ASCII only and no trailing dot: a browser sends an IDN host in its
        // punycode form, and the runtime match is a plain string compare.
        uri.IdnHost == uri.Host && !uri.Host.EndsWith('.') &&
        // Exactly the form a browser sends in Origin: an explicit default port
        // (":443") never appears there, and the runtime match is a string compare.
        origin.Equals(uri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The array a field holds: the payload's entries when the field is part of it,
    /// otherwise the entries the given lookup returns (the baseline for the value
    /// after the save, the live configuration for the value now). Blank entries are
    /// dropped, as the runtime drops them (they are the database layer's shrink
    /// tombstones).
    /// </summary>
    private static IReadOnlyList<string> PayloadArrayOrEffective(
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        SettingSectionDefinition section,
        string fieldPath,
        Func<string, string?> effectiveValue)
    {
        foreach (var (path, value) in values)
        {
            if (path.Equals(fieldPath, StringComparison.OrdinalIgnoreCase))
            {
                return value.ValueKind != JsonValueKind.Array
                    ? []
                    : value.EnumerateArray()
                        .Where(item => item.ValueKind == JsonValueKind.String)
                        .Select(item => item.GetString()!.Trim())
                        .Where(entry => entry.Length > 0)
                        .ToList();
            }
        }

        return EffectiveArray(effectiveValue, section.FullKey(fieldPath));
    }

    /// <summary>
    /// Reads a configuration array through the flat key lookup. Configuration keeps
    /// element <c>i</c> at <c>{key}:{i}</c> and gives the array key itself no value;
    /// a startup snapshot instead keeps the whole array at the key, joined by
    /// <see cref="SettingValueReader.ArraySeparator"/>. Both are read. Blank entries
    /// (shrink tombstones) are skipped, not read as the end.
    /// </summary>
    private static IReadOnlyList<string> EffectiveArray(Func<string, string?> effectiveValue, string fullKey)
    {
        var entries = new List<string>();
        for (var index = 0; effectiveValue($"{fullKey}:{index}") is { } entry; index++)
        {
            if (!string.IsNullOrWhiteSpace(entry))
            {
                entries.Add(entry.Trim());
            }
        }

        if (entries.Count == 0 && effectiveValue(fullKey) is { } joined)
        {
            entries.AddRange(joined.Split(SettingValueReader.ArraySeparator)
                .Where(entry => !string.IsNullOrWhiteSpace(entry))
                .Select(entry => entry.Trim()));
        }

        return entries;
    }

    /// <summary>
    /// A timed lock must come before the hard one: <c>MaxFailedAttempts</c> (Max′)
    /// below <c>ConsecutiveFailureLimit</c> (Hard′), judged on the values as they
    /// will be after the save. At Max′ ≥ Hard′ the failure statement, which tests
    /// the hard limit first, would make the first lock the hard one, and the
    /// per-address ceiling would silently become Hard′. Checked only when the save
    /// names either field, so a reset to file values is never refused for a file
    /// value (the normalizer clamps that one at run time).
    /// </summary>
    private static void ValidateLockThresholds(
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        SettingSectionDefinition section,
        List<Error> errors,
        Func<string, string?> afterSaveFallback)
    {
        const string thresholdField = "MaxFailedAttempts";
        const string limitField = "ConsecutiveFailureLimit";
        if (!values.Any(v => v.Key.Equals(thresholdField, StringComparison.OrdinalIgnoreCase)
                || v.Key.Equals(limitField, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        // A key absent from every layer runs with the class default.
        var defaults = new PasswordSettings();
        var threshold = int.TryParse(PayloadOrEffective(values, section, thresholdField, afterSaveFallback), out var t)
            ? t
            : defaults.MaxFailedAttempts;
        var limit = int.TryParse(PayloadOrEffective(values, section, limitField, afterSaveFallback), out var l)
            ? l
            : defaults.ConsecutiveFailureLimit;

        if (threshold >= limit)
        {
            errors.Add(SystemSettingsErrors.InvalidFieldValue(
                thresholdField, $"must be below {limitField} ({limit}), so a timed lock comes before the hard one."));
        }
    }

    /// <summary>
    /// The browser-session idle limit is 0 (none) or at least twice the access-token
    /// lifetime (OI-155, owner decision D-C-1 (a)). An application counts a use of its
    /// SSO session only when it refreshes, about once per access-token lifetime, and
    /// its sign-in ends with that session (D-155-9); with a shorter limit, a person at
    /// work in an application, or in the console, is signed out at each token expiry.
    /// Judged on the values as they will be after a save or reset of EITHER section:
    /// this section's field from the payload or the after-save fallback, the other
    /// section's from the running configuration, which the write does not change. A
    /// key absent from every layer runs with its class default. The startup path does
    /// not check it, so an existing configuration keeps starting.
    /// </summary>
    private static void ValidateIdleLimitAgainstAccessTokenLifetime(
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        SettingSectionDefinition section,
        List<Error> errors,
        Func<string, string?> afterSaveFallback,
        Func<string, string?> liveValue)
    {
        const string idleKey = "IdentityProvider:IdpBrowserSessionIdleMinutes";
        const string accessKey = "Jwt:AccessTokenLifetimeMinutes";
        const string idleField = "IdpBrowserSessionIdleMinutes";
        const string accessField = "AccessTokenLifetimeMinutes";

        var savingIdentityProvider = section.Key == "IdentityProvider";
        var idleText = savingIdentityProvider
            ? PayloadOrEffective(values, section, idleField, afterSaveFallback)
            : liveValue(idleKey);
        var accessText = savingIdentityProvider
            ? liveValue(accessKey)
            : PayloadOrEffective(values, section, accessField, afterSaveFallback);

        // As the running code reads them: a negative idle value is the default, and
        // anything above 1440 is 1440 (IdentityProviderSettings.BrowserSessionIdleLimitFor).
        var idle = (int)IdentityProviderSettings.BrowserSessionIdleLimitFor(
            int.TryParse(idleText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)
                ? i
                : IdentityProviderSettings.DefaultIdpBrowserSessionIdleMinutes).TotalMinutes;
        var access = int.TryParse(accessText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var a)
            ? a
            : new JwtSettings().AccessTokenLifetimeMinutes;

        if (idle == 0 || (long)idle >= 2L * access)
        {
            return;
        }

        const string why = "an application counts a use of the single sign-on session only when it renews its access token, so a shorter idle limit signs people out while they work.";

        // Never suggest a value the field cannot hold: the idle limit is at most 1440, and the
        // access-token lifetime at least 1.
        errors.Add(savingIdentityProvider
            ? SystemSettingsErrors.InvalidFieldValue(
                idleField,
                2L * access > MaxIdleMinutes
                    ? $"must be 0, since twice {accessKey} ({access}) is above this field's maximum of {MaxIdleMinutes}: {why}"
                    : $"must be 0 or at least twice {accessKey} ({access}), so at least {2L * access}: {why}")
            : SystemSettingsErrors.InvalidFieldValue(
                accessField,
                idle / 2 < 1
                    ? $"cannot be kept with {idleKey} at {idle}: set that limit to 0, or to at least twice this lifetime, in the identity provider settings first: {why}"
                    : $"must be at most half of {idleKey} ({idle}), so at most {idle / 2}, unless that limit is 0: {why}"));
    }

    private const int MaxIdleMinutes = 1440;

    /// <summary>
    /// S25 (ARR-0800): the sign-in comparison's baseline window may not be longer than the
    /// sign-in history is kept, or it would read a window whose rows are already deleted.
    /// The retention is the other section's value in force now, as the sweep reads it
    /// (within its bounds); a save of this section does not change it. Checked only when the
    /// save CHANGES the field: the console sends every override of the section on each save,
    /// so a pair already in force is not re-judged when another field (the mode, for one) is
    /// saved, and a reset to file values is never refused for a file value (the comparison
    /// applies the smaller of the two at run time).
    /// </summary>
    private static void ValidateBaselineWithinRetention(
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        SettingSectionDefinition section,
        List<Error> errors,
        Func<string, string?> liveValue)
    {
        const string field = nameof(RiskSettings.BaselineDays);
        const string retentionKey = $"{AccountDeletionSettings.SectionName}:{nameof(AccountDeletionSettings.LoginAttemptRetentionDays)}";
        if (!values.Any(v => v.Key.Equals(field, StringComparison.OrdinalIgnoreCase))
            || !int.TryParse(PayloadOrEffective(values, section, field, liveValue), NumberStyles.Integer, CultureInfo.InvariantCulture, out var baselineDays)
            || IsUnchanged(baselineDays, liveValue(section.FullKey(field)), new RiskSettings().BaselineDays, RiskSettings.MinDays, RiskSettings.MaxDays))
        {
            return;
        }

        var retention = new AccountDeletionSettings
        {
            LoginAttemptRetentionDays = int.TryParse(liveValue(retentionKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out var r)
                ? r
                : new AccountDeletionSettings().LoginAttemptRetentionDays,
        }.EffectiveLoginAttemptRetentionDays;

        if (baselineDays > retention)
        {
            errors.Add(SystemSettingsErrors.InvalidFieldValue(
                field,
                $"must be at most {retentionKey} ({retention}): the sign-in history older than that is already deleted."));
        }
    }

    /// <summary>
    /// S25 (ARR-0800, the other side of <see cref="ValidateBaselineWithinRetention"/>): the
    /// sign-in history may not be kept for less time than the sign-in comparison reads, or
    /// the sweep would delete the rows the comparison's window still counts. Judged on the
    /// two values as they run: this save's retention as the sweep applies it (within its
    /// bounds), and <c>Risk:BaselineDays</c> as the comparison applies it (within 30–365),
    /// from the running configuration, which this save does not change. Checked only when the
    /// save CHANGES the field (the console sends every override of the section on each save,
    /// so a retention already in force is not re-judged when another field is saved), and a
    /// reset to file values is never refused (the comparison applies the smaller of the two
    /// at run time).
    /// </summary>
    private static void ValidateRetentionCoversBaseline(
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        SettingSectionDefinition section,
        List<Error> errors,
        Func<string, string?> liveValue)
    {
        const string field = nameof(AccountDeletionSettings.LoginAttemptRetentionDays);
        const string baselineKey = $"{RiskSettings.SectionName}:{nameof(RiskSettings.BaselineDays)}";
        if (!values.Any(v => v.Key.Equals(field, StringComparison.OrdinalIgnoreCase))
            || !int.TryParse(PayloadOrEffective(values, section, field, liveValue), NumberStyles.Integer, CultureInfo.InvariantCulture, out var retentionDays)
            || IsUnchanged(
                retentionDays, liveValue(section.FullKey(field)), new AccountDeletionSettings().LoginAttemptRetentionDays,
                AccountDeletionSettings.MinLoginAttemptRetentionDays, AccountDeletionSettings.MaxRetentionDays))
        {
            return;
        }

        var retention = new AccountDeletionSettings { LoginAttemptRetentionDays = retentionDays }
            .EffectiveLoginAttemptRetentionDays;
        var baseline = Math.Clamp(
            int.TryParse(liveValue(baselineKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out var b)
                ? b
                : new RiskSettings().BaselineDays,
            RiskSettings.MinDays,
            RiskSettings.MaxDays);

        if (retention < baseline)
        {
            errors.Add(SystemSettingsErrors.InvalidFieldValue(
                field,
                $"must be at least {baselineKey} ({baseline}): the sign-in comparison reads that many days of sign-in history. Lower {baselineKey} first."));
        }
    }

    /// <summary>
    /// Whether a saved day count is the one already in force, compared as the bounded value
    /// the running code applies: the payload's, and the running configuration's (the class
    /// default when no layer sets it). A value already in force is not re-judged by a rule
    /// that compares it with another section.
    /// </summary>
    private static bool IsUnchanged(int saved, string? runningText, int defaultValue, int min, int max)
    {
        var running = int.TryParse(runningText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) ? r : defaultValue;
        return Math.Clamp(saved, min, max) == Math.Clamp(running, min, max);
    }

    /// <summary>
    /// Sign-up without a password needs email sending on (OI-215): such an account signs
    /// in only with a code emailed to it. Judged on the values as they will be after a
    /// save or reset of EITHER section, as the idle-limit rule above is: this section's
    /// field from the payload or the after-save fallback, the other section's from the
    /// running configuration. A key absent from every layer runs with its class default
    /// (both on). The run-time half is <c>SignUpRequirements</c>, which asks for a
    /// password while email is off whatever the switch says.
    /// </summary>
    private static void ValidatePasswordlessSignUpHasEmail(
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        SettingSectionDefinition section,
        List<Error> errors,
        Func<string, string?> afterSaveFallback,
        Func<string, string?> liveValue)
    {
        const string passwordKey = "Registration:PasswordAtSignUp";
        const string emailKey = "Email:Enabled";
        const string passwordField = "PasswordAtSignUp";
        const string emailField = "Enabled";

        var savingRegistration = section.Key == "Registration";
        var passwordText = savingRegistration
            ? PayloadOrEffective(values, section, passwordField, afterSaveFallback)
            : liveValue(passwordKey);
        var emailText = savingRegistration
            ? liveValue(emailKey)
            : PayloadOrEffective(values, section, emailField, afterSaveFallback);

        var passwordAtSignUp = bool.TryParse(passwordText, out var p) ? p : new RegistrationSettings().PasswordAtSignUp;
        var emailEnabled = bool.TryParse(emailText, out var e) ? e : new EmailSettings().Enabled;

        if (!passwordAtSignUp && !emailEnabled)
        {
            errors.Add(SystemSettingsErrors.PasswordlessSignUpRequiresEmail(savingRegistration ? passwordField : emailField));
        }
    }

    /// <summary>
    /// S13 (BD8, TS10), in Production only: the sitekey after the save may be neither one of
    /// Cloudflare's testing sitekeys, which pass every check, nor empty while the Turnstile secret
    /// is set. An empty sitekey with a secret is a setup fault the check refuses to judge by
    /// (Misconfigured), not a way to switch it off: Mode Off is that way, and it is logged.
    /// </summary>
    private static void ValidateBotDefense(
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        SettingSectionDefinition section,
        List<Error> errors,
        Func<string, string?> afterSaveValue,
        Func<string, string?> runningValue,
        bool isProduction)
    {
        if (!isProduction)
        {
            return;
        }

        var siteKey = PayloadOrEffective(values, section, "SiteKey", afterSaveValue)?.Trim() ?? string.Empty;
        if (TurnstileTestingKeys.IsTestingKey(siteKey))
        {
            errors.Add(SystemSettingsErrors.InvalidFieldValue(
                "SiteKey", "must not be one of Cloudflare's testing sitekeys in Production: they pass every check."));
        }
        else if (siteKey.Length == 0
            && !string.IsNullOrWhiteSpace(runningValue(section.FullKey("TurnstileSecret")))
            && !IsOff(PayloadOrEffective(values, section, "Mode", afterSaveValue)))
        {
            errors.Add(SystemSettingsErrors.InvalidFieldValue(
                "SiteKey", "must stay set while the Turnstile secret is set; to switch the check off, set Mode to Off."));
        }
    }

    /// <summary>
    /// Whether a saved Mode value is Off: with the check off, an empty sitekey beside a set secret
    /// is no fault (the break-glass and the card's reset leave exactly that; REVIEW 167 F7).
    /// </summary>
    private static bool IsOff(string? mode) =>
        Enum.TryParse<BotDefenseMode>(mode?.Trim(), ignoreCase: true, out var parsed) && parsed == BotDefenseMode.Off;

    /// <summary>
    /// The payload's value when the field is part of it, otherwise what the given
    /// lookup returns. With the live configuration that is the value NOW, not after
    /// the save: an omitted field falls back to the baseline once the row is replaced.
    /// </summary>
    private static string? PayloadOrEffective(
        IReadOnlyList<KeyValuePair<string, JsonElement>> values,
        SettingSectionDefinition section,
        string fieldPath,
        Func<string, string?> effectiveValue)
    {
        foreach (var (path, value) in values)
        {
            if (path.Equals(fieldPath, StringComparison.OrdinalIgnoreCase))
            {
                return value.ValueKind switch
                {
                    JsonValueKind.String => value.GetString(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => value.GetRawText()
                };
            }
        }

        return effectiveValue(section.FullKey(fieldPath));
    }
}
