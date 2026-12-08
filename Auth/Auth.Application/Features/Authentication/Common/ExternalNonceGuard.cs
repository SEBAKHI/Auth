using System.Globalization;
using System.Text;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using ErrorOr;
using Microsoft.Extensions.Logging;

namespace Auth.Application.Features.Authentication.Common;

/// <summary>
/// One provider sign-in's nonce, as the endpoint received it, with what the log
/// line needs to tell a replay attempt from a broken client.
/// </summary>
/// <param name="Provider">The provider the token claims to come from.</param>
/// <param name="Nonce">The value the caller says the token was minted with.</param>
/// <param name="NonceCookie">The hash this server stored when it issued one, if the browser sent it.</param>
/// <param name="IpAddress">The client address, as the resolver reads it.</param>
/// <param name="UserAgent">The caller's user agent. Attacker-chosen: logged only after cleaning.</param>
public sealed record ExternalNonceAttempt(
    string Provider,
    string? Nonce,
    string? NonceCookie,
    string? IpAddress,
    string? UserAgent);

/// <summary>
/// The one rule deciding whether a provider sign-in's nonce is trustworthy,
/// shared by every anonymous endpoint that accepts a provider ID token.
/// </summary>
/// <remarks>
/// Two endpoints take a provider token from an unauthenticated caller — sign-in
/// and pending-deletion recovery — and a check that guarded only one of them
/// would simply move the way in rather than close it.
/// <para>
/// What is actually being established: that the nonce sealed inside the token was
/// issued by THIS server to THIS browser. A browser-generated value cannot show
/// that, because the same request carries both the token and the value it is
/// compared against — whoever holds a stolen token reads the nonce out of it and
/// sends the matching value. Pairing the value with a cookie only this browser
/// holds is what a replayer cannot reproduce.
/// </para>
/// <para>
/// Always enforced. There is no setting that turns it off (S10): a switch that
/// one console click flips would reopen the replay for every account at once.
/// </para>
/// </remarks>
public class ExternalNonceGuard
{
    /// <summary>The longest user agent a rejection line carries.</summary>
    public const int MaxLoggedUserAgentLength = 200;

    /// <summary>
    /// The longest client address a rejection line carries: an IPv6 address with a zone fits.
    /// Where the API is reached without the gateway, the address is the first forwarded entry
    /// as the caller sent it.
    /// </summary>
    public const int MaxLoggedAddressLength = 64;

    private readonly ICredentialHasher _credentialHasher;
    private readonly ILogger<ExternalNonceGuard> _logger;

    public ExternalNonceGuard(ICredentialHasher credentialHasher, ILogger<ExternalNonceGuard> logger)
    {
        _credentialHasher = credentialHasher;
        _logger = logger;
    }

    /// <summary>
    /// Checks the presented nonce against the browser's cookie, and writes the one
    /// rejection line when it fails.
    /// </summary>
    /// <returns>
    /// Success when the pair holds. The provider still compares the value to the
    /// token's own claim afterwards; this only establishes where the value came
    /// from. Every failure answers the same <see cref="ExternalAuthErrors.NonceRequired"/>,
    /// so a caller cannot learn which half failed; only the log says.
    /// </returns>
    public ErrorOr<Success> Validate(ExternalNonceAttempt attempt)
    {
        var reason = Evaluate(attempt.Nonce, attempt.NonceCookie);
        if (reason is null)
        {
            return Result.Success;
        }

        // The address and agent sit inside the message text: the log file writes the
        // rendered message only. The nonce, the cookie and the token are never logged.
        _logger.LogWarning(
            "External login rejected for provider {Provider}: the nonce was absent or not issued to this browser (reason {Reason}, client {ClientIp}, agent {UserAgent})",
            attempt.Provider,
            reason,
            ForLog(attempt.IpAddress, MaxLoggedAddressLength, "unknown"),
            ForLog(attempt.UserAgent, MaxLoggedUserAgentLength, "none"));

        return ExternalAuthErrors.NonceRequired;
    }

    private string? Evaluate(string? nonce, string? nonceCookie)
    {
        if (string.IsNullOrEmpty(nonce))
        {
            return "MissingNonce";
        }

        if (string.IsNullOrEmpty(nonceCookie))
        {
            return "MissingCookie";
        }

        return _credentialHasher.Verify(CredentialPurpose.ExternalNonce, nonce, nonceCookie)
            ? null
            : "Mismatch";
    }

    /// <summary>
    /// The caller chooses its user agent (and, without the gateway, its forwarded address),
    /// so a line break in it would write a second, forged log line, and a bidirectional
    /// override would show the rest of the line reversed in a viewer that honours it. Control
    /// characters, the two Unicode line separators, format characters and lone surrogate halves
    /// become spaces, and the value is cut short.
    /// </summary>
    private static string ForLog(string? value, int maxLength, string absent)
    {
        if (string.IsNullOrEmpty(value))
        {
            return absent;
        }

        var length = Math.Min(value.Length, maxLength);
        var cleaned = new StringBuilder(length);
        for (var i = 0; i < length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < length && char.IsLowSurrogate(value[i + 1]))
            {
                cleaned.Append(c).Append(value[++i]);
                continue;
            }

            cleaned.Append(IsUnsafeInALogLine(c) ? ' ' : c);
        }

        return cleaned.ToString();
    }

    private static bool IsUnsafeInALogLine(char c) =>
        char.IsControl(c)
        || char.IsSurrogate(c)
        || c is '\u2028' or '\u2029'
        || char.GetUnicodeCategory(c) == UnicodeCategory.Format;
}
