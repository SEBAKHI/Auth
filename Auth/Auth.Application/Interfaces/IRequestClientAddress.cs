using Auth.Domain.Enums;

namespace Auth.Application.Interfaces;

/// <summary>
/// The current request's client address and where it was learned (S25, AD2).
/// </summary>
/// <param name="Address">The address, as text; null when the request carried none.</param>
/// <param name="Provenance">Where it was learned.</param>
public readonly record struct ClientAddress(string? Address, ClientAddressProvenance Provenance)
{
    /// <summary>No request, or nothing known about its address: never compared.</summary>
    public static ClientAddress None => new(null, ClientAddressProvenance.Socket);

    /// <summary>
    /// The provenance of an address a caller reports for this request: this address's own
    /// when the two are the same address, <see cref="ClientAddressProvenance.Socket"/>
    /// otherwise. A caller that passes another address than the request's (a recovery exit
    /// that read the connection, a future caller) is never compared as if the gateway had
    /// stated it.
    /// </summary>
    public ClientAddressProvenance ProvenanceOf(string? reportedAddress) =>
        Address is not null && string.Equals(Address, reportedAddress, StringComparison.Ordinal)
            ? Provenance
            : ClientAddressProvenance.Socket;
}

/// <summary>
/// Request-scoped port for the client address of the current request, read where the
/// request is (the API layer), so the application layer never reads a header. Outside a
/// request it answers <see cref="ClientAddress.None"/>.
/// </summary>
public interface IRequestClientAddress
{
    /// <summary>The current request's client address.</summary>
    ClientAddress Current { get; }
}
