using Auth.Application.Interfaces;
using Auth.Domain.Enums;

namespace Auth_API.Common;

/// <summary>
/// The current request's client address for the sign-in comparison (S25, AD2): the address
/// <see cref="ClientIpResolver"/> reads, the gateway's statement in production, marked
/// <see cref="ClientAddressProvenance.Gateway"/>. Outside a request there is no address.
/// </summary>
/// <remarks>
/// Until the gateway's statement is verified on every hop (S15), the first
/// <c>X-Forwarded-For</c> entry is taken as stated: the gateway-token check refuses a request
/// that did not come through the gateway in production, so a caller who reaches the API
/// directly cannot choose it there. This is the stand-in the plan names (AD2).
/// </remarks>
public sealed class RequestClientAddress(IHttpContextAccessor httpContextAccessor) : IRequestClientAddress
{
    /// <inheritdoc />
    public ClientAddress Current =>
        httpContextAccessor.HttpContext is { } context
            ? new ClientAddress(ClientIpResolver.Resolve(context), ClientAddressProvenance.Gateway)
            : ClientAddress.None;
}
