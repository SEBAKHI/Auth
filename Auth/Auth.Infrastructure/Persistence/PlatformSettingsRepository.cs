using System.Text.Json;
using System.Text.Json.Serialization;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Constants;
using Auth.Domain.ValueObjects;
using Dapper;

namespace Auth.Infrastructure.Persistence;

/// <summary>
/// Dapper implementation of the platform settings repository.
/// </summary>
public class PlatformSettingsRepository : IPlatformSettingsRepository
{
    private readonly IDbConnectionFactory _connectionFactory;

    public PlatformSettingsRepository(IDbConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    /// <inheritdoc />
    public async Task<PlatformSettings?> GetAsync(CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var dto = await connection.QueryFirstOrDefaultAsync<PlatformSettingsDto>(@"
            SELECT [Id], [PlatformName], [LogoUrl], [LogoUrlDark], [FaviconUrl], [ModifiedAt], [ModifiedBy], [Theme], [LogoHeightPx],
                   [HeadingFontKey], [HeadingFontName], [BodyFontKey], [BodyFontName], [HiddenLanguages],
                   [LoginPanelShown]
            FROM [dbo].[PlatformSettings]
            WHERE [Id] = @Id",
            new { Id = PlatformSettings.SingletonId });

        return dto?.ToEntity();
    }

    /// <inheritdoc />
    public async Task UpdateAsync(PlatformSettings settings, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        // Upsert: the row is normally seeded at deploy time, but stay
        // resilient if the seed step has not run on this environment.
        await connection.ExecuteAsync(@"
            MERGE [dbo].[PlatformSettings] AS target
            USING (SELECT @Id AS [Id]) AS source
            ON target.[Id] = source.[Id]
            WHEN MATCHED THEN
                UPDATE SET
                    [PlatformName] = @PlatformName,
                    [LogoUrl] = @LogoUrl,
                    [LogoUrlDark] = @LogoUrlDark,
                    [FaviconUrl] = @FaviconUrl,
                    [ModifiedAt] = @ModifiedAt,
                    [ModifiedBy] = @ModifiedBy
            WHEN NOT MATCHED THEN
                INSERT ([Id], [PlatformName], [LogoUrl], [LogoUrlDark], [FaviconUrl], [ModifiedAt], [ModifiedBy])
                VALUES (@Id, @PlatformName, @LogoUrl, @LogoUrlDark, @FaviconUrl, @ModifiedAt, @ModifiedBy);",
            new
            {
                settings.Id,
                settings.PlatformName,
                settings.LogoUrl,
                settings.LogoUrlDark,
                settings.FaviconUrl,
                settings.ModifiedAt,
                settings.ModifiedBy
            });
    }

    /// <inheritdoc />
    public async Task UpdateThemeAsync(PlatformSettings settings, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        await connection.ExecuteAsync(@"
            MERGE [dbo].[PlatformSettings] AS target
            USING (SELECT @Id AS [Id]) AS source
            ON target.[Id] = source.[Id]
            WHEN MATCHED THEN
                UPDATE SET
                    [Theme] = @Theme,
                    [ModifiedAt] = @ModifiedAt,
                    [ModifiedBy] = @ModifiedBy
            WHEN NOT MATCHED THEN
                INSERT ([Id], [PlatformName], [Theme], [ModifiedAt], [ModifiedBy])
                VALUES (@Id, @PlatformName, @Theme, @ModifiedAt, @ModifiedBy);",
            new
            {
                settings.Id,
                settings.PlatformName,
                Theme = ThemeJson.Write(settings.Theme),
                settings.ModifiedAt,
                settings.ModifiedBy
            });
    }

    /// <inheritdoc />
    public async Task UpdateLogoHeightAsync(PlatformSettings settings, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        await connection.ExecuteAsync(new CommandDefinition(@"
            MERGE [dbo].[PlatformSettings] AS target
            USING (SELECT @Id AS [Id]) AS source
            ON target.[Id] = source.[Id]
            WHEN MATCHED THEN
                UPDATE SET
                    [LogoHeightPx] = @LogoHeightPx,
                    [ModifiedAt] = @ModifiedAt,
                    [ModifiedBy] = @ModifiedBy
            WHEN NOT MATCHED THEN
                INSERT ([Id], [PlatformName], [LogoHeightPx], [ModifiedAt], [ModifiedBy])
                VALUES (@Id, @PlatformName, @LogoHeightPx, @ModifiedAt, @ModifiedBy);",
            new
            {
                settings.Id,
                settings.PlatformName,
                LogoHeightPx = settings.LogoHeight?.Px,
                settings.ModifiedAt,
                settings.ModifiedBy
            },
            cancellationToken: cancellationToken));
    }

    /// <inheritdoc />
    public async Task UpdateFontsAsync(PlatformSettings settings, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        var heading = settings.FontFor(FontRole.Heading);
        var body = settings.FontFor(FontRole.Body);
        await connection.ExecuteAsync(new CommandDefinition(@"
            MERGE [dbo].[PlatformSettings] AS target
            USING (SELECT @Id AS [Id]) AS source
            ON target.[Id] = source.[Id]
            WHEN MATCHED THEN
                UPDATE SET
                    [HeadingFontKey] = @HeadingFontKey,
                    [HeadingFontName] = @HeadingFontName,
                    [BodyFontKey] = @BodyFontKey,
                    [BodyFontName] = @BodyFontName,
                    [ModifiedAt] = @ModifiedAt,
                    [ModifiedBy] = @ModifiedBy
            WHEN NOT MATCHED THEN
                INSERT ([Id], [PlatformName], [HeadingFontKey], [HeadingFontName], [BodyFontKey], [BodyFontName], [ModifiedAt], [ModifiedBy])
                VALUES (@Id, @PlatformName, @HeadingFontKey, @HeadingFontName, @BodyFontKey, @BodyFontName, @ModifiedAt, @ModifiedBy);",
            new
            {
                settings.Id,
                settings.PlatformName,
                HeadingFontKey = heading?.Key,
                HeadingFontName = heading?.FamilyName,
                BodyFontKey = body?.Key,
                BodyFontName = body?.FamilyName,
                settings.ModifiedAt,
                settings.ModifiedBy
            },
            cancellationToken: cancellationToken));
    }

    /// <inheritdoc />
    public async Task UpdateHiddenLanguagesAsync(PlatformSettings settings, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        await connection.ExecuteAsync(new CommandDefinition(@"
            MERGE [dbo].[PlatformSettings] AS target
            USING (SELECT @Id AS [Id]) AS source
            ON target.[Id] = source.[Id]
            WHEN MATCHED THEN
                UPDATE SET
                    [HiddenLanguages] = @HiddenLanguages,
                    [ModifiedAt] = @ModifiedAt,
                    [ModifiedBy] = @ModifiedBy
            WHEN NOT MATCHED THEN
                INSERT ([Id], [PlatformName], [HiddenLanguages], [ModifiedAt], [ModifiedBy])
                VALUES (@Id, @PlatformName, @HiddenLanguages, @ModifiedAt, @ModifiedBy);",
            new
            {
                settings.Id,
                settings.PlatformName,
                HiddenLanguages = HiddenLanguagesJson.Write(settings.HiddenLanguages),
                settings.ModifiedAt,
                settings.ModifiedBy
            },
            cancellationToken: cancellationToken));
    }

    /// <inheritdoc />
    public async Task UpdateLoginPanelShownAsync(PlatformSettings settings, CancellationToken cancellationToken)
    {
        using var connection = await _connectionFactory.CreateConnectionAsync(cancellationToken);

        await connection.ExecuteAsync(new CommandDefinition(@"
            MERGE [dbo].[PlatformSettings] AS target
            USING (SELECT @Id AS [Id]) AS source
            ON target.[Id] = source.[Id]
            WHEN MATCHED THEN
                UPDATE SET
                    [LoginPanelShown] = @LoginPanelShown,
                    [ModifiedAt] = @ModifiedAt,
                    [ModifiedBy] = @ModifiedBy
            WHEN NOT MATCHED THEN
                INSERT ([Id], [PlatformName], [LoginPanelShown], [ModifiedAt], [ModifiedBy])
                VALUES (@Id, @PlatformName, @LoginPanelShown, @ModifiedAt, @ModifiedBy);",
            new
            {
                settings.Id,
                settings.PlatformName,
                settings.LoginPanelShown,
                settings.ModifiedAt,
                settings.ModifiedBy
            },
            cancellationToken: cancellationToken));
    }

    /// <summary>
    /// The stored form of <see cref="HiddenLanguages"/>: a JSON array of codes, or
    /// NULL when none is hidden. Reading never fails, as for the appearance: a value that does
    /// not parse reads as none hidden, and what it names is filtered by the domain's rules
    /// (<see cref="HiddenLanguages.FromStored"/>).
    /// </summary>
    public static class HiddenLanguagesJson
    {
        public static string? Write(HiddenLanguages hidden) =>
            hidden.Codes.Count == 0 ? null : JsonSerializer.Serialize(hidden.Codes);

        public static HiddenLanguages Read(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return HiddenLanguages.None;
            }

            try
            {
                return HiddenLanguages.FromStored(JsonSerializer.Deserialize<string?[]>(json));
            }
            catch (JsonException)
            {
                return HiddenLanguages.None;
            }
        }
    }

    /// <summary>
    /// The stored form of <see cref="PlatformTheme"/>: registry names,
    /// <c>#rrggbb</c> colours and size steps. Reading goes back through
    /// <see cref="PlatformTheme.Create"/>, so a row edited by hand into an
    /// invalid appearance (or naming a colour a later registry dropped) renders
    /// as the shipped preset rather than as a half-built palette.
    /// </summary>
    /// <remarks>
    /// Reading never fails: every sign-in page renders this value. A row saved
    /// before the size choices existed has none, and reads with the default
    /// sizes and its own colours; so does a row whose sizes alone are invalid
    /// (an unknown step, a height out of bounds, or a value of the wrong JSON
    /// type), because a height cannot leave a palette half built. The sizes
    /// are therefore read field by field, never as part of the row's type.
    /// The header icon size likewise: absent (saved before it existed, or the
    /// default, which is never written) or unreadable, it reads as the default.
    /// The optional choices (<see cref="ThemeOptionalChoices"/>) are written only
    /// when made, and each is read on its own: one that this build cannot read,
    /// or that no longer fits the rest, reads as unmade and costs nothing else.
    /// </remarks>
    public static class ThemeJson
    {
        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        /// <summary>A stored size that cannot be read; <see cref="PlatformTheme.Create"/> refuses it.</summary>
        private static readonly ThemeSizeChoice Unreadable = new(string.Empty);

        public static string? Write(PlatformTheme theme) =>
            theme == PlatformTheme.Default ? null : Serialize(theme);

        /// <summary>
        /// The stored form of any appearance, the shipped preset included: for an
        /// application, NULL means "none saved", not "the preset". An application's row also
        /// names the choices that are its own (<c>own</c>); the platform's never does.
        /// </summary>
        public static string Serialize(PlatformTheme theme, ThemeOwnChoices? own = null) =>
            JsonSerializer.Serialize(
                new ThemeRow(
                    Row(theme.Base),
                    Row(theme.Theme),
                    Row(theme.Chart),
                    theme.Radius,
                    theme.MenuAccent,
                    Element(theme.ControlSize),
                    Element(theme.TableRowHeight),
                    theme.HeaderIconSize == ThemePresets.DefaultHeaderIconSize
                        ? null
                        : JsonSerializer.SerializeToElement(theme.HeaderIconSize, Options))
                {
                    Card = Element(theme.Optional.Card),
                    CardBorder = Element(theme.Optional.CardBorder),
                    Sidebar = Element(theme.Optional.Sidebar),
                    SidebarActive = Element(theme.Optional.SidebarActive),
                    ControlSizeTablet = Element(theme.Optional.ControlSizeTablet),
                    ControlSizePhone = Element(theme.Optional.ControlSizePhone),
                    TableRowHeightTablet = Element(theme.Optional.TableRowHeightTablet),
                    TableRowHeightPhone = Element(theme.Optional.TableRowHeightPhone),
                    Own = own is null ? null : JsonSerializer.SerializeToElement(own.Names, Options),
                },
                Options);

        public static PlatformTheme Read(string? json) => ReadOrNull(json) ?? PlatformTheme.Default;

        /// <summary>
        /// As <see cref="Read"/>, but null where nothing usable is stored: an
        /// application whose row holds no readable appearance shows the platform's.
        /// </summary>
        public static PlatformTheme? ReadOrNull(string? json)
        {
            if (ReadRow(json) is not { } row)
            {
                return null;
            }

            var headerIconSize = HeaderIconSize(row.HeaderIconSize);
            var theme = Create(row, Size(row.ControlSize), Size(row.TableRowHeight), headerIconSize);
            if (theme.IsError)
            {
                theme = Create(row, ThemeSizeChoice.Default, ThemeSizeChoice.Default, headerIconSize);
            }

            return theme.IsError ? null : WithOptional(theme.Value, row);
        }

        /// <summary>
        /// The choices an application's row names as its own. No list, or one that is not a list,
        /// is null: every choice, which is what the row was saved as. An empty list names none.
        /// </summary>
        public static ThemeOwnChoices? ReadOwn(string? json) =>
            ReadRow(json)?.Own is { ValueKind: JsonValueKind.Array } own
                ? ThemeOwnChoices.FromStored(
                    [.. own.EnumerateArray().Select(name => name.ValueKind == JsonValueKind.String ? name.GetString() : null)])
                : null;

        private static ThemeRow? ReadRow(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<ThemeRow>(json, Options);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static ErrorOr.ErrorOr<PlatformTheme> Create(
            ThemeRow row, ThemeSizeChoice controlSize, ThemeSizeChoice tableRowHeight, string headerIconSize) =>
            PlatformTheme.Create(
                Choice(row.Base),
                Choice(row.Theme),
                Choice(row.Chart),
                row.Radius,
                row.MenuAccent,
                controlSize,
                tableRowHeight,
                headerIconSize);

        /// <summary>
        /// The stored optional choices added one at a time, each kept only if
        /// the appearance accepts it. A device's controls come before its rows,
        /// so a row is judged against the controls it was saved beside.
        /// </summary>
        private static PlatformTheme WithOptional(PlatformTheme theme, ThemeRow row)
        {
            theme = Keep(theme, theme.Optional with { Card = OptionalChoice(row.Card) });
            theme = Keep(theme, theme.Optional with { CardBorder = OptionalChoice(row.CardBorder) });
            theme = Keep(theme, theme.Optional with { Sidebar = OptionalChoice(row.Sidebar) });
            theme = Keep(theme, theme.Optional with { SidebarActive = OptionalChoice(row.SidebarActive) });
            theme = Keep(theme, theme.Optional with { ControlSizeTablet = OptionalSize(row.ControlSizeTablet) });
            theme = Keep(theme, theme.Optional with { ControlSizePhone = OptionalSize(row.ControlSizePhone) });
            theme = Keep(theme, theme.Optional with { TableRowHeightTablet = OptionalSize(row.TableRowHeightTablet) });
            return Keep(theme, theme.Optional with { TableRowHeightPhone = OptionalSize(row.TableRowHeightPhone) });
        }

        private static PlatformTheme Keep(PlatformTheme theme, ThemeOptionalChoices optional)
        {
            var with = PlatformTheme.Create(
                theme.Base,
                theme.Theme,
                theme.Chart,
                theme.Radius,
                theme.MenuAccent,
                theme.ControlSize,
                theme.TableRowHeight,
                theme.HeaderIconSize,
                optional);
            return with.IsError ? theme : with.Value;
        }

        /// <summary>A stored optional colour: absent, or not of the stored form, reads as unmade.</summary>
        private static ThemeColorChoice? OptionalChoice(JsonElement? stored) =>
            stored is { ValueKind: JsonValueKind.Object } element && Text(element, "preset") is { } preset
                ? new ThemeColorChoice(preset, Text(element, "light"), Text(element, "dark"))
                : null;

        /// <summary>A stored optional size: absent reads as unmade, unreadable as a choice that is refused.</summary>
        private static ThemeSizeChoice? OptionalSize(JsonElement? stored) =>
            stored is null or { ValueKind: JsonValueKind.Null } ? null : Size(stored);

        private static string? Text(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        private static ChoiceRow Row(ThemeColorChoice choice) => new(choice.Preset, choice.Light, choice.Dark);

        private static JsonElement? Element(ThemeSizeChoice? choice) =>
            choice is null ? null : JsonSerializer.SerializeToElement(new SizeRow(choice.Preset, choice.Px), Options);

        private static JsonElement? Element(ThemeColorChoice? choice) =>
            choice is null ? null : JsonSerializer.SerializeToElement(Row(choice), Options);

        private static ThemeColorChoice? Choice(ChoiceRow? row) =>
            row is null ? null : new ThemeColorChoice(row.Preset, row.Light, row.Dark);

        /// <summary>
        /// A stored size: absent or null (saved before the size choices
        /// existed) reads as the default; anything but
        /// <c>{"preset": text, "px": whole number}</c> is unreadable and reads
        /// as a choice <see cref="PlatformTheme.Create"/> refuses, so only the
        /// sizes fall back.
        /// </summary>
        private static ThemeSizeChoice Size(JsonElement? stored)
        {
            if (stored is not { } element || element.ValueKind == JsonValueKind.Null)
            {
                return ThemeSizeChoice.Default;
            }

            if (element.ValueKind != JsonValueKind.Object
                || !element.TryGetProperty("preset", out var preset)
                || preset.ValueKind != JsonValueKind.String)
            {
                return Unreadable;
            }

            if (!element.TryGetProperty("px", out var px) || px.ValueKind == JsonValueKind.Null)
            {
                return new ThemeSizeChoice(preset.GetString()!);
            }

            return px.ValueKind == JsonValueKind.Number && px.TryGetInt32(out var value)
                ? new ThemeSizeChoice(preset.GetString()!, value)
                : Unreadable;
        }

        /// <summary>
        /// The stored header icon size: a known name, or the default for
        /// anything else (absent, null, not text, or a name this build does not know).
        /// </summary>
        private static string HeaderIconSize(JsonElement? stored) =>
            stored is { ValueKind: JsonValueKind.String } element
                && element.GetString() is { } name
                && ThemePresets.HeaderIconSizes.Contains(name)
                ? name
                : ThemePresets.DefaultHeaderIconSize;

        private sealed record ChoiceRow(string Preset, string? Light, string? Dark);

        private sealed record SizeRow(string Preset, int? Px);

        private sealed record ThemeRow(
            ChoiceRow? Base,
            ChoiceRow? Theme,
            ChoiceRow? Chart,
            string? Radius,
            string? MenuAccent,
            JsonElement? ControlSize,
            JsonElement? TableRowHeight,
            JsonElement? HeaderIconSize)
        {
            public JsonElement? Card { get; init; }
            public JsonElement? CardBorder { get; init; }
            public JsonElement? Sidebar { get; init; }
            public JsonElement? SidebarActive { get; init; }
            public JsonElement? ControlSizeTablet { get; init; }
            public JsonElement? ControlSizePhone { get; init; }
            public JsonElement? TableRowHeightTablet { get; init; }
            public JsonElement? TableRowHeightPhone { get; init; }
            public JsonElement? Own { get; init; }
        }
    }

    private record PlatformSettingsDto
    {
        public Guid Id { get; init; }
        public string PlatformName { get; init; } = string.Empty;
        public string? LogoUrl { get; init; }
        public string? LogoUrlDark { get; init; }
        public string? FaviconUrl { get; init; }
        public DateTime? ModifiedAt { get; init; }
        public Guid? ModifiedBy { get; init; }
        public string? Theme { get; init; }
        public int? LogoHeightPx { get; init; }
        public string? HeadingFontKey { get; init; }
        public string? HeadingFontName { get; init; }
        public string? BodyFontKey { get; init; }
        public string? BodyFontName { get; init; }
        public string? HiddenLanguages { get; init; }
        public bool LoginPanelShown { get; init; } = true;

        public PlatformSettings ToEntity() => new(
            Id,
            PlatformName,
            LogoUrl,
            LogoUrlDark,
            FaviconUrl,
            ModifiedAt,
            ModifiedBy,
            ThemeJson.Read(Theme),
            LogoHeight.FromStored(LogoHeightPx),
            Fonts(),
            HiddenLanguagesJson.Read(HiddenLanguages),
            LoginPanelShown);

        private Dictionary<FontRole, PlatformFont> Fonts()
        {
            var fonts = new Dictionary<FontRole, PlatformFont>();
            if (PlatformFont.FromStored(HeadingFontKey, HeadingFontName) is { } heading)
            {
                fonts[FontRole.Heading] = heading;
            }

            if (PlatformFont.FromStored(BodyFontKey, BodyFontName) is { } body)
            {
                fonts[FontRole.Body] = body;
            }

            return fonts;
        }
    }
}
