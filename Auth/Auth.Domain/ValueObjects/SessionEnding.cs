namespace Auth.Domain.ValueObjects;

/// <summary>
/// Which of a person's sessions an act ends together with what it writes, and the reason their rows keep.
/// </summary>
/// <remarks>No invariant can fail on its inputs, so the constructor is public.</remarks>
public sealed record class SessionEnding
{
    /// <param name="exceptSessionId">The one session that stays, the caller's own; null ends every one.</param>
    /// <param name="reason">The reason recorded on each ended row.</param>
    public SessionEnding(Guid? exceptSessionId, string reason)
    {
        ExceptSessionId = exceptSessionId;
        Reason = reason;
    }

    /// <summary>Gets the one session that stays; null when every one ends.</summary>
    public Guid? ExceptSessionId { get; }

    /// <summary>Gets the reason recorded on each ended row.</summary>
    public string Reason { get; }
}
