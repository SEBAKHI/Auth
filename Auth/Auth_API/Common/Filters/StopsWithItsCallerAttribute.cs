namespace Auth_API.Common.Filters;

/// <summary>
/// Marks an action that stops when its caller leaves, although it is not a read: the exception to
/// <see cref="StartedActFilter"/>. The guard test lists every action that carries it, by name.
/// </summary>
/// <param name="reason">Why stopping is right for this action; never empty.</param>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class StopsWithItsCallerAttribute(string reason) : Attribute
{
    /// <summary>Why stopping is right for this action.</summary>
    public string Reason { get; } = reason;
}
