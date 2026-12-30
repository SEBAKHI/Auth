using Auth.Shared.Diagnostics;
using Auth.Shared.Http.ErrorContract;
using Auth.Shared.RateLimiting;
using Auth_API.Tests.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// The one refusal both hosts answer a limit with (<see cref="RateLimitRejection.Refuse"/>): the wait is rounded up and
/// never 0, the line and the header say the same number, and the body is left to the error contract.
/// <c>RateLimitVisibilityGuardTests</c> holds that each host's handler refuses through it.
/// </summary>
/// <remarks>Deliberate breaks, each seen red here: the floor of 1 removed; the wait truncated instead of rounded up.</remarks>
public sealed class RateLimitRejectionTests
{
    private static readonly RateLimitAddress Client = RateLimitAddress.Parse("2001:db8:7:1::10");

    private readonly CapturingLogger<RateLimitRejectionTests> _lines = new();

    [Theory]
    [InlineData(-0.2, 1)]
    [InlineData(0, 1)]
    [InlineData(0.4, 1)]
    [InlineData(1, 1)]
    [InlineData(1.2, 2)]
    [InlineData(59.01, 60)]
    public async Task TheWait_IsRoundedUp_AndNeverZero_InTheHeaderAndInTheLine(double left, int told)
    {
        await using var services = Services();
        var context = Request(services);

        RateLimitRejection.Refuse(context, "Test", "auth", Client, person: null, left);

        context.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        context.Response.Headers.RetryAfter.ToString().Should().Be($"{told}");
        _lines.Entries.Should().ContainSingle().Which.Message.Should().Be(
            $"Rate limit refused GET /api/v1/things: limiter auth, client 2001:db8:7:1::/64, person none, retry after {told}s");
    }

    [Fact]
    public async Task TheLine_NamesThePersonWhoseOwnAllowanceRanOut()
    {
        await using var services = Services();

        RateLimitRejection.Refuse(Request(services), "Test", "token", Client, "6f9619ff-8b86-d011-b42d-00c04fc964ff", 5);

        _lines.Entries.Should().ContainSingle().Which.Message.Should().Contain(
            "limiter token, client 2001:db8:7:1::/64, person 6f9619ff-8b86-d011-b42d-00c04fc964ff, retry after 5s");
    }

    /// <summary>A handler's placeholder never reaches the client: the refusal carries the transport code alone.</summary>
    [Fact]
    public async Task TheRefusal_TakesAwayTheCodeAHandlerRecorded_AndWritesNoBody()
    {
        await using var services = Services();
        var context = Request(services);
        context.Items[ProblemItems.Code] = "User.AccountLocked";
        context.Items[ProblemItems.Args] = new object[] { 5 };
        using var body = new MemoryStream();
        context.Response.Body = body;

        RateLimitRejection.Refuse(context, "Test", "authorize", Client, person: null, 3);

        context.Items.Should().NotContainKey(ProblemItems.Code).And.NotContainKey(ProblemItems.Args);
        body.Length.Should().Be(0, "the status-code pages write the problem");
        context.Response.ContentType.Should().BeNull();
    }

    private ServiceProvider Services()
    {
        var factory = new Mock<ILoggerFactory>();
        factory.Setup(loggers => loggers.CreateLogger("Test")).Returns(_lines);
        return new ServiceCollection()
            .AddSingleton(factory.Object)
            .AddSingleton(TestRefusalTally.New())
            .BuildServiceProvider();
    }

    private static DefaultHttpContext Request(IServiceProvider services)
    {
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/v1/things";
        return context;
    }
}
