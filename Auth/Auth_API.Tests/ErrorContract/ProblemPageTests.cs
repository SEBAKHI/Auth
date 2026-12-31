using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Auth.Shared.Diagnostics;
using Auth.Shared.Http.ErrorContract;
using Auth.Shared.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Auth_API.Tests.ErrorContract;

/// <summary>
/// The page of the error contract (ADR 0001): a person's own browser window that is told to come back later reads one
/// sentence in its language and has one link that sends the same request again, and everybody else reads the problem
/// as JSON. On the hosts of the contract's own tests: the API's wiring, where MVC's problem writer is registered
/// first, and the contract alone, as the gateway wires it.
/// </summary>
/// <remarks>
/// Deliberate breaks, each seen red here: the page's writer registered after the others; <c>Sec-Fetch-Dest</c> not
/// asked; <c>Accept</c> asked in its place; the status not asked; the sentence not encoded; the address written into
/// the link; the policy's hash as hex; the direction fixed.
/// </remarks>
public sealed class ProblemPageTests : IAsyncLifetime
{
    /// <summary>Text a page would run if it repeated what a request says.</summary>
    private const string Hostile = "\"><form action=//example.com><script>alert(1)</script>";

    /// <summary>The label of the link, as the web apps' own button says it.</summary>
    private static readonly Dictionary<string, string> TryAgain = new()
    {
        ["en"] = "Try again",
        ["ar"] = "إعادة المحاولة",
        ["tr"] = "Tekrar dene",
        ["fr"] = "Réessayer",
        ["zh"] = "重试",
        ["ur"] = "دوبارہ کوشش کریں",
        ["fa"] = "تلاش دوباره",
    };

    private static readonly string[] RightToLeft = ["ar", "ur", "fa"];

    private readonly Dictionary<string, IHost> _hosts = [];

    public async Task InitializeAsync()
    {
        _hosts["API"] = await ApiErrorContractTests.StartHostAsync(Services, Endpoints);
        _hosts["contract alone"] = await ErrorPipelineTests.StartHostAsync(Services, Endpoints);
    }

    public async Task DisposeAsync()
    {
        foreach (var host in _hosts.Values)
        {
            await host.StopAsync();
            host.Dispose();
        }
    }

    private static void Services(IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<RefusalTally>();
    }

    private static void Endpoints(IEndpointRouteBuilder endpoints)
    {
        // An empty answer, as a limiter, the gateway's proxy and a failed dependency leave one: the 429 is a limit's own.
        endpoints.MapMethods("/answers/{status:int}/{**rest}", ["GET", "POST"], (HttpContext http, int status) =>
        {
            if (status == StatusCodes.Status429TooManyRequests)
            {
                RateLimitRejection.Refuse(http, "Test", "auth", RateLimitAddress.Parse("203.0.113.7"), person: null, 41.2);
                return;
            }

            http.Response.StatusCode = status;
        });
        endpoints.MapGet("/faults/{**rest}", (HttpContext _) => { throw new InvalidOperationException(ProblemResponse.SecretExceptionText); });
        endpoints.MapGet("/sentence-with-markup", (HttpContext http) =>
        {
            http.Items[ProblemItems.Code] = "Image.FileTooLarge";
            http.Items[ProblemItems.Args] = new object[] { Hostile };
            http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        });
    }

    #region The page

    public static TheoryData<string, string, int, string> EveryLanguage()
    {
        var data = new TheoryData<string, string, int, string>();
        foreach (var host in new[] { "API", "contract alone" })
        {
            foreach (var language in TryAgain.Keys)
            {
                data.Add(host, "/answers/429", 429, language);
                data.Add(host, "/faults", 500, language);
                data.Add(host, "/answers/503", 503, language);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryLanguage))]
    public async Task AWindowToldToComeBackLater_ReadsTheProblemsSentenceInItsLanguage_AndOneLink(
        string host, string path, int status, string language)
    {
        var problem = await SendAsync(host, path, language: language);
        var response = await SendAsync(host, path, "document", language: language);

        response.StatusCode.Should().Be((HttpStatusCode)status);
        response.Content.Headers.ContentType!.ToString().Should().Be("text/html; charset=utf-8");
        response.Content.Headers.ContentLanguage.Should().Equal(language);
        RetryAfter(response).Should().Be(RetryAfter(problem), "the wait is the problem's own");
        if (status == StatusCodes.Status429TooManyRequests)
        {
            RetryAfter(response).Should().Be("42");
        }

        var sentence = JsonDocument.Parse(await problem.Content.ReadAsStringAsync()).RootElement.GetProperty("detail").GetString();
        sentence.Should().NotBeNullOrWhiteSpace();
        var page = await response.Content.ReadAsStringAsync();
        page.Should().StartWith("<!DOCTYPE html>")
            .And.Contain($"""<html lang="{language}" dir="{(RightToLeft.Contains(language) ? "rtl" : "ltr")}">""");
        TextOf(page, "title").Should().Be(sentence);
        TextOf(page, "h1").Should().Be(sentence);
        TextOf(page, "a").Should().Be(TryAgain[language]);
    }

    [Fact]
    public async Task TheSentence_IsAnotherInEachLanguage()
    {
        var sentences = new HashSet<string>();
        foreach (var language in TryAgain.Keys)
        {
            sentences.Add(TextOf(await PageAsync("API", "/answers/429", language), "h1"));
        }

        sentences.Should().HaveCount(7);
    }

    [Theory]
    [InlineData("API", 500)]
    [InlineData("API", 502)]
    [InlineData("API", 504)]
    [InlineData("contract alone", 502)]
    [InlineData("contract alone", 504)]
    public async Task EveryAnswerOfTheServersOwn_IsThePage(string host, int status)
    {
        var response = await SendAsync(host, $"/answers/{status}", "document");

        response.StatusCode.Should().Be((HttpStatusCode)status);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
    }

    [Theory]
    [InlineData("API")]
    [InlineData("contract alone")]
    public async Task ThePage_AllowsItsOwnStyleAlone_ByTheHashOfWhatArrives(string host)
    {
        var response = await SendAsync(host, "/answers/429", "document", language: "ar");
        var page = await response.Content.ReadAsByteArrayAsync();
        var start = page.AsSpan().IndexOf("<style>"u8) + "<style>".Length;
        var length = page.AsSpan(start).IndexOf("</style>"u8);
        length.Should().BePositive();

        var hash = Convert.ToBase64String(SHA256.HashData(page.AsSpan(start, length)));

        response.Headers.GetValues("Content-Security-Policy").Should().Equal(
            $"default-src 'none'; style-src 'sha256-{hash}'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'");
    }

    /// <summary>
    /// Nothing of the request stands in the page: one that is made of markup everywhere gets, byte for byte, the page of
    /// one that says nothing.
    /// </summary>
    [Theory]
    [InlineData("API", "/answers/429")]
    [InlineData("API", "/faults")]
    [InlineData("API", "/answers/503")]
    [InlineData("contract alone", "/answers/429")]
    [InlineData("contract alone", "/faults")]
    [InlineData("contract alone", "/answers/503")]
    public async Task ThePage_HoldsNothingOfTheRequest_AndRunsNothing(string host, string path)
    {
        var plain = await PageAsync(host, path);

        var hostile = Uri.EscapeDataString(Hostile);
        var response = await SendAsync(host, $"{path}/{hostile}?return={hostile}&{hostile}=1", "document", headers: Hostile);
        var page = await response.Content.ReadAsStringAsync();

        page.Should().Be(plain);
        response.Headers.Concat(response.Content.Headers).SelectMany(header => header.Value)
            .Should().NotContain(value => value.Contains("example.com", StringComparison.OrdinalIgnoreCase));
        page.Should().NotContainEquivalentOf("<script").And.NotContainEquivalentOf("<form").And.NotContainEquivalentOf("http-equiv");
        Regex.IsMatch(page, @"\son\w+\s*=", RegexOptions.IgnoreCase).Should().BeFalse("no attribute runs a script");
        Regex.Matches(page, @"\b(?:href|src|action|srcset|style)\s*=", RegexOptions.IgnoreCase).Should().ContainSingle("the one link");
        page.Should().Contain("""<a href="">""", "an empty address is the one the window is at");
    }

    [Theory]
    [InlineData("API")]
    [InlineData("contract alone")]
    public async Task TheSentence_IsWrittenAsText_WhateverItHolds(string host)
    {
        var page = await PageAsync(host, "/sentence-with-markup");

        TextOf(page, "h1").Should().Contain(Hostile, "the sentence carries the value");
        page.Should().NotContain("<form").And.NotContain("<script").And.NotContain("\">" + "<form");
    }

    #endregion

    #region Not the page

    public static TheoryData<string, string?, string, string, int> EverybodyElse()
    {
        var data = new TheoryData<string, string?, string, string, int>();
        foreach (var host in new[] { "API", "contract alone" })
        {
            foreach (var status in new[] { 429, 500, 503 })
            {
                data.Add(host, "empty", "GET", "*/*", status);
                data.Add(host, "iframe", "GET", "text/html,*/*", status);
                data.Add(host, null, "GET", "text/html,*/*", status);
                data.Add(host, null, "GET", "", status);
                data.Add(host, "document", "POST", "text/html,*/*", status);
            }

            foreach (var status in new[] { 400, 403, 404, 409 })
            {
                data.Add(host, "document", "GET", "text/html,*/*", status);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EverybodyElse))]
    public async Task EverybodyElse_AndEveryOtherAnswer_IsTheProblemAsJson(
        string host, string? dest, string method, string accept, int status)
    {
        var response = await SendAsync(host, $"/answers/{status}", dest, method, accept);

        response.StatusCode.Should().Be((HttpStatusCode)status);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        response.Headers.Contains("Content-Security-Policy").Should().BeFalse("the page's policy is the page's");
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        // The framework's table has no type for a 429.
        string[] type = status == StatusCodes.Status429TooManyRequests ? [] : ["type"];
        body.EnumerateObject().Select(member => member.Name).Should().BeEquivalentTo(
            [.. type, "title", "status", "detail", "instance", "traceId", "code"]);
        body.GetProperty("code").GetString().Should().Be(TransportErrorCodes.For(status));
        body.GetProperty("instance").GetString().Should().Be($"/answers/{status}");
    }

    #endregion

    /// <summary>The text of the page's one <paramref name="element"/>, as a browser reads it.</summary>
    private static string TextOf(string page, string element)
    {
        var found = Regex.Matches(page, $@"<{element}(?:\s[^>]*)?>([^<]*)</{element}>");
        return WebUtility.HtmlDecode(found.Should().ContainSingle($"the page has one {element}").Subject.Groups[1].Value);
    }

    private static string? RetryAfter(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Retry-After", out var values) ? string.Join(",", values) : null;

    private async Task<string> PageAsync(string host, string path, string language = "en")
    {
        var response = await SendAsync(host, path, "document", language: language);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<HttpResponseMessage> SendAsync(
        string host, string path, string? dest = null, string method = "GET", string accept = "", string language = "en", string? headers = null)
    {
        using var client = _hosts[host].GetTestClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.TryAddWithoutValidation("Accept-Language", language);
        if (dest is not null)
        {
            request.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", dest);
        }

        if (accept.Length > 0)
        {
            request.Headers.TryAddWithoutValidation("Accept", accept);
        }

        if (headers is not null)
        {
            foreach (var name in new[] { "User-Agent", "Referer", "Origin", "Cookie", "X-Correlation-ID", "X-Forwarded-Host", "X-Forwarded-For" })
            {
                request.Headers.TryAddWithoutValidation(name, headers).Should().BeTrue();
            }
        }

        return await client.SendAsync(request);
    }
}
