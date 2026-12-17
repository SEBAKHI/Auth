using System.Net.Http.Headers;
using Auth.Shared.Http;

namespace API_Gateway.Forwarding;

/// <summary>
/// Stamps the proof of the client address on a request the gateway forwards (OI-332): run after the
/// gateway sets <c>X-Forwarded-For</c> to the client it observed, it signs that value exactly as it is sent
/// (<see cref="ForwardedForProof"/>).
/// </summary>
/// <remarks>
/// Every copy of the proof header a client sends is removed first, always, as the gateway token is: a
/// forwarded request carries the gateway's proof or none. Without a key, or without exactly one
/// <c>X-Forwarded-For</c> value, nothing is stamped, and the Auth API counts the request on the gateway's
/// own address. Written over the outgoing headers alone, so it is tested without a proxy.
/// </remarks>
public static class ForwardedForProofStamp
{
    /// <summary>The header the gateway sets to the client it observed.</summary>
    public const string ForwardedForHeader = "X-Forwarded-For";

    /// <summary>Removes any proof a client sent, then signs the one <c>X-Forwarded-For</c> value when there is a key.</summary>
    public static void Apply(HttpRequestHeaders outgoing, ForwardedForProof? proof)
    {
        outgoing.Remove(ForwardedForProof.HeaderName);

        if (proof is null
            || !outgoing.TryGetValues(ForwardedForHeader, out var values)
            || values.ToArray() is not [var forwardedFor])
        {
            return;
        }

        outgoing.TryAddWithoutValidation(ForwardedForProof.HeaderName, proof.Sign(forwardedFor));
    }
}
