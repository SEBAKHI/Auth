using Auth.Application.Features.Passkeys.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Passkeys.PasskeyLookup;

/// <summary>
/// Answers whether an address has a live passkey of the RP ID in force (OI-280, D-S20-10).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>One read of the passkeys for every address, known or not: the repository's single
/// statement. Nothing is written, and nothing is logged here: a line per answer would be a
/// record of who holds a passkey.</item>
/// <item>False while passkeys do not run (the endpoint answers 404 then; a switch-off between
/// the gate and this read answers as an address without a passkey), and for every address
/// without a live passkey of the RP ID in force: unknown, deleted, none, all revoked, or bound
/// to another RP ID.</item>
/// <item>The account's state is not read: a locked, deactivated, unconfirmed account, or one
/// waiting for deletion, answers true when it holds a passkey. The passkey sign-in judges those
/// as it does today.</item>
/// <item>The same read names the account the address belongs to, which this lookup tells its
/// network's allowance (OI-326 B2): a sign-in of that account from the same network, within the
/// window, gives the lookup's place back. The answer is the same either way, and so is the work:
/// one read, and for a known address one entry in memory, never the address.</item>
/// <item>Once this handler runs, both reads run to the end even if the caller leaves, so a lookup
/// whose page gave up waiting still names its account, and its give-back no longer depends on the
/// caller (OI-326 B2, review rounds). Before that, a caller who leaves during model binding or
/// validation names nothing, and a sign-in that overtakes a read still running finds nothing to
/// give back: both fail closed, the place staying counted until its window ends. The allowance
/// already bounds how many lookups one network can start.</item>
/// </list>
/// </remarks>
public sealed class PasskeyLookupQueryHandler : IRequestHandler<PasskeyLookupQuery, ErrorOr<bool>>
{
    private readonly PasskeyFeature _feature;
    private readonly IUserPasskeyRepository _passkeys;
    private readonly IPasskeyLookupAllowance _allowance;

    public PasskeyLookupQueryHandler(PasskeyFeature feature, IUserPasskeyRepository passkeys, IPasskeyLookupAllowance allowance)
    {
        _feature = feature;
        _passkeys = passkeys;
        _allowance = allowance;
    }

    public async Task<ErrorOr<bool>> Handle(PasskeyLookupQuery request, CancellationToken cancellationToken)
    {
        // Neither read takes the caller's cancellation (see the remarks): the account this lookup
        // names is what lets a sign-in give its place back.
        // The gate asked the same question before the action ran; in one request the answer is
        // read once (PasskeyFeature keeps it per scope), so this costs no second read.
        var relyingParty = await _feature.RelyingPartyAsync(CancellationToken.None);
        if (relyingParty is null)
        {
            return false;
        }

        var found = await _passkeys.LookUpForEmailAsync(request.Email, relyingParty.RpId, CancellationToken.None);
        if (found.AccountId is { } account)
        {
            _allowance.AccountAsked(SignInProof.Account(account));
        }

        return found.HasLivePasskey;
    }
}
