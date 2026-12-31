using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Auth_Localization.Resources;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace Auth.Shared.Http.ErrorContract;

/// <summary>
/// The contract's problem as a page, for a person whose own browser window is told to come back later: one sentence
/// in their language, and one link that sends the same request again.
/// </summary>
/// <remarks>
/// It writes only where the request is fine and the server cannot answer it now, so the same request may succeed
/// later: a 429 or a 5xx to a GET. A 400, a 403 or a 404 would fail again behind that link, and a POST would lose its
/// form. <c>Sec-Fetch-Dest: document</c> is what a browser says of a navigation of the window itself: a frame, a
/// <c>fetch</c> and a program do not say it, and a page cannot. Everybody else reads the problem as JSON (ADR 0001).
/// <para>
/// A second writer of the same problem, never a second author: the code, the sentence and the wait come from the
/// contract's one customization. The page holds no value of the request. An empty <c>href</c> is the address the
/// window is at.
/// </para>
/// </remarks>
internal sealed class ProblemPageWriter(
    IOptions<ProblemDetailsOptions> problems, IStringLocalizer<AuthMessages> labels) : IProblemDetailsWriter
{
    /// <summary>The page's only style. The policy allows it by its hash, so no other style and no script runs.</summary>
    private const string Style =
        ":root{color-scheme:light dark;--fg:#18181b;--bg:#fff}" +
        "@media(prefers-color-scheme:dark){:root{--fg:#fafafa;--bg:#09090b}}" +
        "body{margin:0;min-height:100vh;display:grid;place-items:center;background:var(--bg);color:var(--fg);" +
        "font:16px/1.6 system-ui,-apple-system,\"Segoe UI\",Roboto,\"Noto Sans Arabic\",sans-serif}" +
        "main{max-width:28rem;padding:1.5rem;text-align:center}" +
        "h1{font-size:1.25rem;line-height:1.5;font-weight:600;margin:0 0 1.5rem}" +
        "a{display:inline-block;padding:.625rem 1.25rem;border-radius:.5rem;background:var(--fg);color:var(--bg);font-weight:500;text-decoration:none}";

    private static readonly string Policy =
        $"default-src 'none'; style-src 'sha256-{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(Style)))}'; " +
        "base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    public bool CanWrite(ProblemDetailsContext context) =>
        (context.ProblemDetails.Status is StatusCodes.Status429TooManyRequests or >= 500)
        && HttpMethods.IsGet(context.HttpContext.Request.Method)
        && context.HttpContext.Request.Headers[BrowserRequestRule.DestHeader] == "document";

    public ValueTask WriteAsync(ProblemDetailsContext context)
    {
        problems.Value.CustomizeProblemDetails?.Invoke(context);

        var response = context.HttpContext.Response;
        response.ContentType = "text/html; charset=utf-8";
        response.Headers.ContentSecurityPolicy = Policy;

        var culture = CultureInfo.CurrentUICulture;
        var sentence = WebUtility.HtmlEncode(context.ProblemDetails.Detail);
        return new ValueTask(response.WriteAsync(
            $"""
            <!DOCTYPE html>
            <html lang="{culture.Name}" dir="{(culture.TextInfo.IsRightToLeft ? "rtl" : "ltr")}">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{sentence}</title>
            <style>{Style}</style>
            </head>
            <body>
            <main>
            <h1>{sentence}</h1>
            <a href="">{WebUtility.HtmlEncode(labels["TryAgain"])}</a>
            </main>
            </body>
            </html>
            """));
    }
}
