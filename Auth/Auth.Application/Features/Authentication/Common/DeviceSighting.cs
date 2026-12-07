using Auth.Domain.Enums;

namespace Auth.Application.Features.Authentication.Common;

/// <summary>
/// What the device ledger said about one sign-in: whether the browser was seen
/// before, and whether its owner should be told about it.
/// </summary>
/// <param name="Novelty">Whether the ledger already held this browser.</param>
/// <param name="AlertEligible">
/// True when the new-device notice is due: alerts on, outside the per-user floor, the
/// account has signed in before, and this request either inserted the ledger row (no
/// adoption, no known signature) or, for a platform sign-in that sent no identifier,
/// stamped the existing row (OI-305, rule 2). The row's <c>LastAlertSentAt</c> is
/// stamped exactly then.
/// </param>
public readonly record struct DeviceSighting(DeviceNovelty Novelty, bool AlertEligible)
{
    /// <summary>The ledger could not be read or written: nothing is known and nobody is told.</summary>
    public static DeviceSighting Unknown => new(DeviceNovelty.Unknown, AlertEligible: false);
}
