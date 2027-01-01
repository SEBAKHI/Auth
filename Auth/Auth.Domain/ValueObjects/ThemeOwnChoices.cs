using Auth.Domain.Errors;
using ErrorOr;

namespace Auth.Domain.ValueObjects;

/// <summary>
/// The choices of an application's appearance that are its own. Every other one is the
/// platform's, and the application's pages follow it as it changes.
/// </summary>
/// <remarks>
/// The own choices are named, never the followed ones, so a choice added to the appearance one
/// day is the platform's for every application that has such a list. An application without a
/// list (null beside its <see cref="PlatformTheme"/>) was saved before the list existed: every
/// choice is its own. An empty list is the opposite, and the two are never read as one.
/// </remarks>
public sealed record class ThemeOwnChoices
{
    /// <summary>
    /// Every name a list may hold: the one place they are stated. <c>heights</c> is the six
    /// heights together, since a row is judged against the controls beside it. The side menu's
    /// colours and the header's icon size are the platform's alone, so they are not among them.
    /// The sites' copy is held to this list by <c>own-choices.seam.test.ts</c>.
    /// </summary>
    public static readonly IReadOnlyList<string> AllNames =
    [
        PlatformTheme.BaseSlot,
        PlatformTheme.ThemeSlot,
        PlatformTheme.ChartSlot,
        PlatformTheme.CardSlot,
        PlatformTheme.CardBorderSlot,
        "radius",
        "menuAccent",
        "heights",
    ];

    /// <summary>Every choice is the application's own.</summary>
    public static readonly ThemeOwnChoices Every = new(AllNames);

    /// <summary>Gets the names, each once, in the order of <see cref="AllNames"/>.</summary>
    public IReadOnlyList<string> Names { get; }

    private ThemeOwnChoices(IReadOnlyCollection<string?> names) => Names = [.. AllNames.Where(names.Contains)];

    /// <summary>
    /// The list a request names. <c>Application.AppearanceChoiceUnknown</c> for a name that is
    /// not one of <see cref="AllNames"/>.
    /// </summary>
    public static ErrorOr<ThemeOwnChoices> Create(IReadOnlyCollection<string?> names)
    {
        foreach (var name in names)
        {
            if (!AllNames.Contains(name))
            {
                return ApplicationErrors.AppearanceChoiceUnknown(name);
            }
        }

        return new ThemeOwnChoices(names);
    }

    /// <summary>Rebuilds a stored list. A name this build does not know is left out.</summary>
    public static ThemeOwnChoices FromStored(IReadOnlyCollection<string?> names) => new(names);

    /// <summary>Two lists are equal when they name the same choices.</summary>
    public bool Equals(ThemeOwnChoices? other) => other is not null && Names.SequenceEqual(other.Names);

    /// <inheritdoc />
    public override int GetHashCode() => Names.Aggregate(0, HashCode.Combine);
}
