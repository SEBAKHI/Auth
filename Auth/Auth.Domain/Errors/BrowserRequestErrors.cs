using ErrorOr;

namespace Auth.Domain.Errors;

/// <summary>
/// A browser's request refused before any work or count (OI-326 B3): the browser itself says how
/// and from where the request was made, and no legitimate use of the service makes it that way.
/// </summary>
public static class BrowserRequestErrors
{
    /// <summary>
    /// Made by another site's page through an image, a <c>no-cors</c> fetch or a hidden frame, or by
    /// a page whose origin CORS does not allow. The gateway records the same code, which it cannot
    /// build from here (<c>Auth.Shared.Http.BrowserRequestBarrier.RefusalCode</c>).
    /// </summary>
    public static readonly Error ContextNotAllowed = Error.Forbidden(
        code: "BrowserRequest.ContextNotAllowed",
        description: "Your browser sent this request in a way this service does not accept, for example from a page on another site. Open the app you want to use directly and try again.");
}
