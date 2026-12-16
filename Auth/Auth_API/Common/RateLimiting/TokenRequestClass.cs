using System.Threading.RateLimiting;
using Auth.Shared.Http;
using Auth.Shared.RateLimiting;
using Auth_API.Common.Middleware;

namespace Auth_API.Common.RateLimiting;

/// <summary>A fixed-window allowance: so many requests per so many seconds.</summary>
/// <param name="PermitLimit">The requests allowed in one window.</param>
/// <param name="WindowSeconds">The window's length.</param>
public readonly record struct FixedWindowBudget(int PermitLimit, int WindowSeconds)
{
    /// <summary>The limiter options for this allowance: no queue, a refusal is immediate.</summary>
    public FixedWindowRateLimiterOptions Options() => new()
    {
        PermitLimit = PermitLimit,
        Window = TimeSpan.FromSeconds(WindowSeconds),
        QueueLimit = 0
    };
}

/// <summary>
/// The budget a token request counts in (OI-178), decided by
/// <see cref="Middleware.TokenClientClassificationMiddleware"/> before the "token" policy
/// partitions the request.
/// </summary>
/// <remarks>
/// <para>
/// A request whose client assertion verified counts on its application's budget: a server
/// renewing its people's tokens from one address is no longer held to that address's budget,
/// and nobody without the application's key can spend its budget, because only a verified
/// assertion is counted there. Every other request counts on its address, as before: no
/// assertion, an assertion that did not verify, or one whose jti was already spent.
/// </para>
/// <para>
/// A request is refused at once when its address has spent its allowance of assertions that
/// did not verify: verification reads the database, and this bounds how much of it one address
/// can cause.
/// </para>
/// </remarks>
public abstract class TokenRequestClass
{
    private const string ItemKey = "Auth_API.TokenRequestClass";

    /// <summary>Counted on its client's network, as every token request was on its address before OI-178.</summary>
    public static TokenRequestClass ByAddress { get; } = new Address(apart: null);

    /// <summary>Refused at once, without verifying anything.</summary>
    public static TokenRequestClass Refused { get; } = new RefusedAtOnce();

    /// <summary>Counted on the budget of the application whose key verified the request.</summary>
    public static TokenRequestClass ForApplication(Guid applicationId) => new Application(applicationId);

    /// <summary>
    /// A token exchange (OI-293) of the actor whose delegation key verified the request, never
    /// counted on that application's own budget. With <paramref name="targetApplicationId"/>, an
    /// application open to the actor: counted on the budget of that pair, so one busy target never
    /// refuses the actor's exchanges for another. Without it (an audience nobody opened to the
    /// actor, or none): counted on the actor's one budget of such exchanges, so a delegation key
    /// alone, which needs no person's token to send them, cannot spend the budget the
    /// application's own sign-ins count on (owner decision 2026-12-05). Each the size of an
    /// application's budget.
    /// </summary>
    public static TokenRequestClass ForDelegation(Guid actorApplicationId, Guid? targetApplicationId) =>
        new Delegation(actorApplicationId, targetApplicationId);

    /// <summary>
    /// The class marked on this request. When none was, a request whose rate-limit identity cookie
    /// verified counts on that person (OI-326 PR D: <c>GET</c> and <c>POST end-session</c>, the refresh
    /// and the cookie sign-out); any other on its address. Either in the partition the browser request
    /// barrier counts it apart in, when it does (OI-326 B3: <c>GET end-session</c> reached from another
    /// site, or in another site's frame), else as <see cref="ByAddress"/> for an address.
    /// </summary>
    public static TokenRequestClass Of(HttpContext context) =>
        context.Items.TryGetValue(ItemKey, out var marked) && marked is TokenRequestClass known ? known
        : RateLimitIdentityHolder.Of(context) is { } person ? new Person(person, BrowserRequestBarrier.CountedApart(context))
        : BrowserRequestBarrier.CountedApart(context) is { } apart ? new Address(apart)
        : ByAddress;

    /// <summary>Marks this class on the request, for the rate limiter that runs next.</summary>
    public void MarkOn(HttpContext context) => context.Items[ItemKey] = this;

    /// <summary>
    /// The partition this request counts in. Keys carry the settings version, like every other
    /// policy's, so a saved limit applies to fresh partitions. A request counted on its address
    /// counts on its network (OI-326): an IPv6 address as its /64, whose /48 counts in
    /// <paramref name="wide"/> as well, under the policy's <paramref name="scope"/>.
    /// </summary>
    public abstract RateLimitPartition<string> Partition(
        int settingsVersion,
        RateLimitAddress clientAddress,
        RateLimitWideLayer wide,
        string scope,
        Func<FixedWindowBudget> perAddress,
        Func<FixedWindowBudget> perApplication);

    /// <param name="apart">The partition the browser request barrier counts the request apart in, if any.</param>
    private sealed class Address(string? apart) : TokenRequestClass
    {
        public override RateLimitPartition<string> Partition(
            int settingsVersion, RateLimitAddress clientAddress, RateLimitWideLayer wide, string scope, Func<FixedWindowBudget> perAddress, Func<FixedWindowBudget> perApplication) =>
            RateLimitSubject.Address(clientAddress).FixedWindow(
                BrowserRequestBarrier.PartitionPrefix($"v{settingsVersion}:", apart), wide, scope, () => perAddress().Options());
    }

    /// <summary>
    /// Counted on the person a verified rate-limit identity names (OI-326 PR D), at the address's
    /// numbers and with no /48 layer (Q1), in the partition the barrier counts the request apart in, if
    /// any: a page on another site that keeps sending this person's browser to sign out fills their own
    /// partition apart, never their renewals.
    /// </summary>
    /// <param name="person">The identity's <c>sub</c>.</param>
    /// <param name="apart">The partition the browser request barrier counts the request apart in, if any.</param>
    private sealed class Person(string person, string? apart) : TokenRequestClass
    {
        public override RateLimitPartition<string> Partition(
            int settingsVersion, RateLimitAddress clientAddress, RateLimitWideLayer wide, string scope, Func<FixedWindowBudget> perAddress, Func<FixedWindowBudget> perApplication) =>
            RateLimitSubject.Person(person).FixedWindow(
                BrowserRequestBarrier.PartitionPrefix($"v{settingsVersion}:", apart), wide, scope, () => perAddress().Options());
    }

    private sealed class Application(Guid applicationId) : TokenRequestClass
    {
        public override RateLimitPartition<string> Partition(
            int settingsVersion, RateLimitAddress clientAddress, RateLimitWideLayer wide, string scope, Func<FixedWindowBudget> perAddress, Func<FixedWindowBudget> perApplication) =>
            // "|", never ":": an address key is "v{version}:" followed by a parsed network, so no
            // address can spell an application's key.
            RateLimitPartition.GetFixedWindowLimiter($"v{settingsVersion}|app|{applicationId:N}", _ => perApplication().Options());
    }

    private sealed class Delegation(Guid actorApplicationId, Guid? targetApplicationId) : TokenRequestClass
    {
        /// <summary>The last segment of the actor's key for exchanges nobody opened: never a GUID's "N" form.</summary>
        public const string Unpaired = "unpaired";

        public override RateLimitPartition<string> Partition(
            int settingsVersion, RateLimitAddress clientAddress, RateLimitWideLayer wide, string scope, Func<FixedWindowBudget> perAddress, Func<FixedWindowBudget> perApplication) =>
            // The actor's own key with the target, or "unpaired", after it: no address spells it
            // ("|", never ":"), and a limiter compares whole keys, so none is the application's.
            RateLimitPartition.GetFixedWindowLimiter(
                $"v{settingsVersion}|app|{actorApplicationId:N}|{(targetApplicationId is { } target ? target.ToString("N") : Unpaired)}",
                _ => perApplication().Options());
    }

    private sealed class RefusedAtOnce : TokenRequestClass
    {
        public override RateLimitPartition<string> Partition(
            int settingsVersion, RateLimitAddress clientAddress, RateLimitWideLayer wide, string scope, Func<FixedWindowBudget> perAddress, Func<FixedWindowBudget> perApplication) =>
            RateLimitPartition.Get("refused", _ => new RefusingLimiter());
    }
}
