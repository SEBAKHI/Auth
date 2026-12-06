namespace Auth.Domain.ValueObjects;

/// <summary>
/// When an account last signed in before the sign-in being recorded now, as the
/// statement that wrote the new time found it.
/// </summary>
/// <remarks>
/// Three states, because "never" and "unknown" lead to opposite decisions. A first
/// sign-in stays quiet about its own device; a sign-in whose history could not be
/// read must not, so <see cref="Unknown"/> counts as having signed in before. The
/// <see langword="default"/> value is <see cref="Unknown"/>.
/// </remarks>
public readonly record struct PriorSignIn
{
    private PriorSignIn(bool isKnown, DateTime? lastLoginUtc)
    {
        IsKnown = isKnown;
        LastLoginUtc = lastLoginUtc;
    }

    /// <summary>The statement reported nothing (the account row was not found).</summary>
    public static PriorSignIn Unknown => default;

    /// <summary>The account had never signed in before this sign-in.</summary>
    public static PriorSignIn Never { get; } = new(isKnown: true, lastLoginUtc: null);

    /// <summary>The account last signed in at <paramref name="lastLoginUtc"/>.</summary>
    public static PriorSignIn At(DateTime lastLoginUtc) => new(isKnown: true, lastLoginUtc);

    /// <summary>Whether the database answered at all.</summary>
    public bool IsKnown { get; }

    /// <summary>The previous sign-in time; null when there was none or it is unknown.</summary>
    public DateTime? LastLoginUtc { get; }

    /// <summary>
    /// False only when the database said there was no earlier sign-in. Unknown
    /// counts as true: a notice is never withheld for want of a reading.
    /// </summary>
    public bool HasSignedInBefore => !IsKnown || LastLoginUtc.HasValue;
}
