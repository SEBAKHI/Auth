using System.Collections.Concurrent;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Auth.Infrastructure.Authentication;

/// <summary>
/// <see cref="IRateLimitIdentityRecord"/> in this process's memory (OI-326 PR D, rows 484 (a) and 485 (a)): one slot
/// per person, swept by time.
/// </summary>
/// <remarks>
/// <para>
/// A slot holds the identity the account bar last signed for its person, that identity's end and key id, and when it
/// was signed. Each person's decision is taken under the slot's own lock: one person's reads wait only for that
/// person's signature, and no two of them sign within the same eighth of a lifetime.
/// </para>
/// <para>
/// The eighth is timed on the monotonic clock, as the framework's limiters time their windows, so a step of the wall
/// clock neither stretches nor cuts it. An identity's remaining life is read on the wall clock, as its exp is written.
/// The lifetime is the access token's, read live as the signer reads it.
/// </para>
/// <para>
/// A slot is forgotten once its identity has ended and its eighth has passed, by a sweep that runs at most once per
/// eighth, so the memory follows the persons who read the bar within the last lifetime. Its size is bounded by
/// accounts with a live session, which no one mints at the visitors' numbers, so no bound of its own is needed.
/// </para>
/// </remarks>
public sealed class RateLimitIdentityRecord : IRateLimitIdentityRecord
{
    private readonly ConcurrentDictionary<Guid, Slot> _slots = new();
    private readonly IJwtTokenService _tokens;
    private readonly ISigningKeyMaterial _signingKeys;
    private readonly IOptionsMonitor<JwtSettings> _settings;
    private readonly TimeProvider _clock;
    private readonly ILogger<RateLimitIdentityRecord> _logger;
    private long _nextSweep;

    public RateLimitIdentityRecord(
        IJwtTokenService tokens,
        ISigningKeyMaterial signingKeys,
        IOptionsMonitor<JwtSettings> settings,
        TimeProvider clock,
        ILogger<RateLimitIdentityRecord> logger)
    {
        _tokens = tokens;
        _signingKeys = signingKeys;
        _settings = settings;
        _clock = clock;
        _logger = logger;
    }

    public RateLimitIdentityGrant? ForAccountBar(IdpSession session, DateTime? presentedEndsAt)
    {
        var lifetime = _settings.CurrentValue.AccessTokenLifetime;
        var now = _clock.GetUtcNow().UtcDateTime;

        // The browser's own identity names the session's person and lives at least half a lifetime more: nothing
        // to give. Less than that, and the bar renews it ahead (row 484 (a)), on the same slot as a missing one.
        if (presentedEndsAt is { } presented && presented - now >= lifetime / 2)
        {
            return null;
        }

        var ticks = _clock.GetTimestamp();
        var eighth = lifetime / 8;
        SweepForgotten(now, ticks, eighth);

        while (true)
        {
            var slot = _slots.GetOrAdd(session.UserId, static _ => new Slot());
            lock (slot)
            {
                // Swept between the look-up and the lock: take the person's new slot.
                if (slot.Forgotten)
                {
                    continue;
                }

                return Decide(slot, session, now, ticks, lifetime);
            }
        }
    }

    /// <summary>The person's identity under the slot's lock: the kept one, a new one, or none until the eighth passes.</summary>
    private RateLimitIdentityGrant? Decide(Slot slot, IdpSession session, DateTime now, long ticks, TimeSpan lifetime)
    {
        // Given back unchanged, its exp never extended, while half its lifetime is left and its key still signs:
        // a key the ring dropped may no longer verify anywhere.
        if (slot.Kept is { } kept
            && kept.EndsAt - now >= lifetime / 2
            && string.Equals(kept.Kid, _signingKeys.Current.Key.KeyId, StringComparison.Ordinal))
        {
            return Grant(kept.Identity, session);
        }

        // At most one signature for this person per eighth: inside it, no identity, and the read counts as a
        // visitor's until it passes.
        if (slot.SignedAt is { } signedAt && _clock.GetElapsedTime(signedAt, ticks) < lifetime / 8)
        {
            return null;
        }

        // The eighth starts with the attempt, so a signer that fails is not asked again on every read.
        slot.SignedAt = ticks;
        if (Sign(session) is not { } signed)
        {
            return null;
        }

        slot.Kept = signed;
        return Grant(signed.Identity, session);
    }

    /// <summary>A new identity for the session's person, read back for its end and key id; null when that failed (logged).</summary>
    private Kept? Sign(IdpSession session)
    {
        if (RateLimitIdentityGrant.For(_tokens, _logger, session.UserId, session.ExpiresAt, session.IsPersistent) is not { } grant)
        {
            return null;
        }

        try
        {
            var token = new JsonWebToken(grant.Identity);
            return new Kept(grant.Identity, token.ValidTo, token.Kid);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read back the rate-limit identity signed for user {UserId}", session.UserId);
            return null;
        }
    }

    /// <summary>The identity with the cookie attributes of the session it is given to: its persistence and its end.</summary>
    private static RateLimitIdentityGrant Grant(string identity, IdpSession session) =>
        new(identity, session.IsPersistent ? session.ExpiresAt : null);

    /// <summary>Forgets every slot whose identity has ended and whose eighth has passed, at most once per eighth.</summary>
    private void SweepForgotten(DateTime now, long ticks, TimeSpan eighth)
    {
        var next = Interlocked.Read(ref _nextSweep);
        var after = ticks + (long)(eighth.TotalSeconds * _clock.TimestampFrequency);
        if (ticks < next || Interlocked.CompareExchange(ref _nextSweep, after, next) != next)
        {
            return;
        }

        foreach (var entry in _slots)
        {
            var slot = entry.Value;
            lock (slot)
            {
                var ended = slot.Kept is not { } kept || kept.EndsAt <= now;
                var spaced = slot.SignedAt is not { } signedAt || _clock.GetElapsedTime(signedAt, ticks) >= eighth;
                if (ended && spaced)
                {
                    slot.Forgotten = true;
                    _slots.TryRemove(entry);
                }
            }
        }
    }

    /// <summary>One person's place in the record; read and written under its own lock.</summary>
    private sealed class Slot
    {
        public Kept? Kept { get; set; }

        /// <summary>When this person's last signature was attempted, on the clock's monotonic count.</summary>
        public long? SignedAt { get; set; }

        /// <summary>Set by the sweep under the lock: a reader that finds it takes the person's new slot.</summary>
        public bool Forgotten { get; set; }
    }

    /// <summary>The identity the bar last signed for a person: its token, its end (UTC) and the id of its key.</summary>
    private sealed record Kept(string Identity, DateTime EndsAt, string? Kid);
}
