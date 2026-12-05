using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Auth.Application.Interfaces;
using Auth.Application.Validators.Rules;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Authentication.ClassifyTokenClient;

/// <summary>
/// Answers <see cref="ClassifyTokenClientQuery"/> with the application whose key verified the
/// request's client assertion, or <c>Auth.InvalidClient</c> when it does not verify.
/// </summary>
/// <remarks>
/// <para>
/// The verification is the grant's own (<see cref="IClientAuthenticator.VerifyAsync"/>, with the
/// purpose the grant requires), and the authenticator keeps its answer for the rest of the
/// request, so the grant does not verify a second time.
/// </para>
/// <para>
/// An assertion whose <c>jti</c> was already spent is not counted as its application: whoever
/// captured one valid assertion could otherwise replay it for its lifetime and spend that
/// application's budget, refused by the grant every time but counted first.
/// </para>
/// <para>
/// A token exchange (OI-293) counts on the budget of its pair when its first <c>audience</c>
/// names an application open to the verified actor, so one busy target does not refuse the
/// actor's exchanges for the others. The pair row alone decides the partition, never whether the
/// grant answers. Every other exchange of the actor shares one budget of its own, apart from the
/// one its application's sign-ins count on (owner decision 2026-12-05): a random audience opens no
/// budget, and a delegation key alone cannot get the application's own people refused.
/// </para>
/// </remarks>
public sealed class ClassifyTokenClientQueryHandler : IRequestHandler<ClassifyTokenClientQuery, ErrorOr<VerifiedTokenClient>>
{
    /// <summary>The key purpose each grant authenticates with (OI-171, D-171-2 (a); OI-293).</summary>
    private static readonly FrozenDictionary<string, MachineKeyPurpose> PurposeByGrant =
        new Dictionary<string, MachineKeyPurpose>(StringComparer.Ordinal)
        {
            ["client_credentials"] = MachineKeyPurpose.Machine,
            ["authorization_code"] = MachineKeyPurpose.SignIn,
            ["refresh_token"] = MachineKeyPurpose.SignIn,
            [TokenExchangeGrant.GrantType] = MachineKeyPurpose.Delegation,
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly Regex CodeShape = new(
        SharedValidationRules.CodePattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private readonly IClientAuthenticator _authenticator;
    private readonly IClientAssertionJtiStore _jtis;
    private readonly IApplicationRepository _applications;
    private readonly IApplicationDelegationGrantRepository _pairs;

    public ClassifyTokenClientQueryHandler(
        IClientAuthenticator authenticator,
        IClientAssertionJtiStore jtis,
        IApplicationRepository applications,
        IApplicationDelegationGrantRepository pairs)
    {
        _authenticator = authenticator;
        _jtis = jtis;
        _applications = applications;
        _pairs = pairs;
    }

    public async Task<ErrorOr<VerifiedTokenClient>> Handle(ClassifyTokenClientQuery request, CancellationToken cancellationToken)
    {
        if (request.GrantType is null || !PurposeByGrant.TryGetValue(request.GrantType, out var purpose))
        {
            return AuthErrors.InvalidClient;
        }

        var verified = await _authenticator.VerifyAsync(
            new ClientAssertionRequest(request.AssertionType, request.Assertion, request.ClientId, request.IpAddress),
            purpose,
            cancellationToken);
        if (verified.IsError)
        {
            return verified.Errors;
        }

        var client = verified.Value;
        if (await _jtis.IsSpentAsync(client.ApplicationId, client.Jti, cancellationToken))
        {
            return AuthErrors.InvalidClient;
        }

        var delegation = purpose == MachineKeyPurpose.Delegation;
        var target = delegation
            ? await OpenTargetAsync(request.Audience, client.ApplicationId, cancellationToken)
            : null;
        return new VerifiedTokenClient(client.ApplicationId, client.Jti, client.ExpiresAtUtc, target, delegation);
    }

    /// <summary>
    /// The application <paramref name="audience"/> names when it is open to the actor; null for
    /// none, a value no code can be, the actor itself, or an application not open to it.
    /// </summary>
    private async Task<Guid?> OpenTargetAsync(string? audience, Guid actorApplicationId, CancellationToken cancellationToken)
    {
        // A value no code can be is read nowhere, as the grant refuses it before any read.
        if (string.IsNullOrEmpty(audience)
            || audience.Length > SharedValidationRules.CodeMaxLength
            || !CodeShape.IsMatch(audience))
        {
            return null;
        }

        var target = await _applications.GetByCodeAsync(audience, cancellationToken);
        return target is not null
            && target.Id != actorApplicationId
            && await _pairs.ExistsAsync(target.Id, actorApplicationId, cancellationToken)
                ? target.Id
                : null;
    }
}
