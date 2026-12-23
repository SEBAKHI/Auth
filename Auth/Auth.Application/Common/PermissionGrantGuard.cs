using Auth.Domain.Constants;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ReadModels.Access;
using Auth.Domain.ValueObjects;
using ErrorOr;

namespace Auth.Application.Common;

/// <summary>
/// Enforces one rule across every path that hands authority to someone else:
/// <b>no principal may grant a permission it does not itself hold, nor for longer than it
/// holds it.</b>
/// </summary>
/// <remarks>
/// <para>
/// Without it, "who may grant" and "what may be granted" are separate questions
/// and only the first is asked. A role holding <c>users:manage-permissions</c>
/// passes the endpoint gate and may then hand out <b>any</b> permission row in
/// the table, including the global <c>*</c> — so the holder can promote itself
/// to super-administrator in one call. The same applies to assigning a role:
/// the role's permissions transfer wholesale, so assigning a more powerful role
/// is granting its permissions by another name.
/// </para>
/// <para>
/// This has been latent rather than exploitable only because the platform
/// permission codes were never seeded, which left every built-in role holding
/// nothing. It becomes live the moment they are, which is why it lands first
/// and in its own deployment.
/// </para>
/// <para>
/// <b>Read live, never from the token.</b> Permissions are baked into the JWT
/// when it is minted and stay valid until it expires, so an actor whose
/// authority was revoked a minute ago still carries a token that attests to it.
/// Trusting the claim would let that actor re-issue the revoked permission to
/// another account, where it outlives the revocation. One extra query per grant
/// is the correct price; grants are rare administrative operations.
/// </para>
/// <para>
/// The organization-scoped equivalent already existed as
/// <c>OrganizationErrors.CannotAssignOwnerRole</c>. So did this error and all
/// seven of its translations — <see cref="PermissionErrors.CannotGrantHigherPermission"/>
/// was written, localized, and never thrown by anything.
/// </para>
/// </remarks>
public class PermissionGrantGuard
{
    private readonly IPermissionRepository _permissionRepository;

    public PermissionGrantGuard(IPermissionRepository permissionRepository)
    {
        _permissionRepository = permissionRepository;
    }

    /// <summary>
    /// Confirms the actor's own effective permissions cover every code it is
    /// trying to hand over, for as long as it hands them over.
    /// </summary>
    /// <param name="actorId">Who gives.</param>
    /// <param name="requestedCodes">What is handed over.</param>
    /// <param name="grantEndsAt">
    /// When the grant ends (UTC); null when it does not. Required, with no default: a path that
    /// gives something says until when, and one that only compares two accounts asks
    /// <see cref="EnsureCoversAsync"/>.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <remarks>
    /// Matching uses <see cref="PermissionCode.Matches"/>, the same wildcard
    /// semantics the authorization handler enforces, so a holder of
    /// <c>users:*</c> may grant <c>users:read</c> but not <c>roles:read</c>, and
    /// a holder of <c>*</c> passes everything — which is what keeps the platform
    /// administrable and must never be narrowed.
    /// </remarks>
    public async Task<ErrorOr<Success>> EnsureCanGrantAsync(
        Guid actorId,
        IEnumerable<string> requestedCodes,
        DateTime? grantEndsAt,
        CancellationToken cancellationToken)
    {
        var requested = Distinct(requestedCodes);
        if (requested.Count == 0)
        {
            return Result.Success;
        }

        var held = await _permissionRepository.GetUserEffectiveGrantsAsync(actorId, cancellationToken);

        return HeldPermission.EnsureMayGrant(held, requested, grantEndsAt);
    }

    /// <summary>
    /// Confirms the actor's own effective permissions cover every code in
    /// <paramref name="requestedCodes"/>, where nothing is handed over: an act on an account that
    /// holds them, or a role nobody has yet.
    /// </summary>
    public async Task<ErrorOr<Success>> EnsureCoversAsync(
        Guid actorId,
        IEnumerable<string> requestedCodes,
        CancellationToken cancellationToken)
    {
        var requested = Distinct(requestedCodes);
        if (requested.Count == 0)
        {
            return Result.Success;
        }

        var held = await _permissionRepository.GetUserEffectivePermissionsAsync(actorId, cancellationToken);

        return Covers(held, requested)
            ? Result.Success
            : PermissionErrors.CannotGrantHigherPermission;
    }

    /// <summary>
    /// The codes that giving <paramref name="permissions"/> at one scope asks of the giver: the
    /// permissions themselves and, inside an application, <c>applications:update</c>, which is what
    /// the application's own page asks for.
    /// </summary>
    public static IEnumerable<string> CodesOf(IEnumerable<Permission> permissions, bool insideApplication)
    {
        var codes = permissions.Select(permission => permission.Code.Value);
        return insideApplication ? InsideAnApplication(codes) : codes;
    }

    /// <summary><see cref="CodesOf"/> inside an application, for a caller that has the codes already.</summary>
    public static IEnumerable<string> InsideAnApplication(IEnumerable<string> codes) =>
        codes.Append(PermissionCodes.Applications.Update);

    private static List<string> Distinct(IEnumerable<string> codes) =>
        [.. codes.Where(code => !string.IsNullOrWhiteSpace(code)).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// The rule itself, for a caller that already holds the actor's codes: whether
    /// <paramref name="held"/> covers every code in <paramref name="requested"/>, by
    /// the same wildcard matching. An empty request is covered.
    /// </summary>
    /// <remarks>
    /// <see cref="AccountActionPolicy"/> asks it once per account on a page, after
    /// reading the administrator's codes once, rather than once per account.
    /// </remarks>
    public static bool Covers(IEnumerable<string> held, IEnumerable<string> requested)
    {
        var heldCodes = held.Select(PermissionCode.From).ToList();

        return requested
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .All(code => heldCodes.Any(h => h.Matches(code)));
    }
}
