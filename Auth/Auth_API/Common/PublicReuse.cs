using Microsoft.Net.Http.Headers;

namespace Auth_API.Common;

/// <summary>
/// The one definition of an anonymous answer that is the same for every caller and may be
/// reused for a minute, by the browser or by a shared cache in front of the gateway: a change
/// from the console reaches the next visitor within the minute.
/// </summary>
public static class PublicReuse
{
    /// <summary>The reuse the answer allows: anyone, for sixty seconds.</summary>
    public const string CacheControl = "public, max-age=60";

    /// <summary>
    /// Marks the answer reusable for a minute, and declares that it differs by <c>Origin</c>.
    /// </summary>
    /// <remarks>
    /// The CORS middleware adds <c>Vary: Origin</c> only to the answer for a listed origin. A
    /// shared cache could then store the copy fetched without an <c>Origin</c> (a probe, a
    /// server-side read) and hand it to browsers, which refuse it: it has no
    /// <c>Access-Control-Allow-Origin</c>. When CORS appends its own <c>Origin</c>, the value
    /// repeats, which a list header allows.
    /// </remarks>
    public static void AllowPublicReuseForAMinute(this HttpResponse response)
    {
        response.Headers.CacheControl = CacheControl;
        response.Headers.Append(HeaderNames.Vary, HeaderNames.Origin);
    }
}
