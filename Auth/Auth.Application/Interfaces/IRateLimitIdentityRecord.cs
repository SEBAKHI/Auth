using Auth.Application.DTOs;
using Auth.Domain.Entities;

namespace Auth.Application.Interfaces;

/// <summary>
/// The rate-limit identity the account bar gives a browser (OI-326 PR D; owner's word on deviation rows 484 (a)
/// and 485 (a), 2026-12-17). One record per person, per API instance, keeps the identity the bar last signed for
/// that person, so the bar signs at most once per person per eighth of the current access-token lifetime, and
/// usually once per half-lifetime.
/// </summary>
/// <remarks>
/// <para>
/// The bar asks it for a read with a live session whose browser presented no identity that verifies (row 485), and
/// for one whose identity names the session's person with less than half a lifetime left: the renewal ahead (row
/// 484), so a browsing person's identity never lapses. An identity that names someone else never reaches it: the
/// bar expires that one and signs nothing (review of #231, R2-3).
/// </para>
/// <para>
/// The kept identity is given back, unchanged, while it has at least half a lifetime left and its key is still the
/// current signing key. Its exp is never extended, so it counts no longer after a ban than an access token does.
/// Otherwise a new one is signed, at most once per eighth for the person; inside the eighth there is none, and the
/// read counts as a visitor's until it passes. One holder of many accounts forces at most one signature per account
/// per eighth, and a person's slot is reachable only with that person's own session.
/// </para>
/// </remarks>
public interface IRateLimitIdentityRecord
{
    /// <summary>The identity to give back with this read, or null when there is none to give.</summary>
    /// <param name="session">The live session the bar read: its person, its end and its persistence.</param>
    /// <param name="presentedEndsAt">
    /// The end of the verified identity the request presented, which names the session's person; null when it
    /// presented none, or one that did not verify (expired among them).
    /// </param>
    RateLimitIdentityGrant? ForAccountBar(IdpSession session, DateTime? presentedEndsAt);
}
