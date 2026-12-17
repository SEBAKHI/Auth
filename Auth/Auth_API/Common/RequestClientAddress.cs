using Auth.Application.Interfaces;
using Auth.Domain.Enums;

namespace Auth_API.Common;

/// <summary>
/// The current request's client address for the sign-in comparison (S25, AD2), with where it was really
/// learned (OI-332): what <see cref="IClientAddressResolver"/> computed for the request, so only an address
/// the gateway proved is <see cref="ClientAddressProvenance.Gateway"/> and may be compared. Outside a
/// request there is no address.
/// </summary>
public sealed class RequestClientAddress(IHttpContextAccessor httpContextAccessor, IClientAddressResolver resolver)
    : IRequestClientAddress
{
    /// <inheritdoc />
    public ClientAddress Current =>
        httpContextAccessor.HttpContext is { } context ? resolver.Resolve(context) : ClientAddress.None;
}
