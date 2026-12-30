using Auth.Shared.Http;
using Microsoft.Extensions.Primitives;

namespace Auth_API.Tests.Security;

/// <summary>
/// Review of #234 (R2-35): the one rule both secret headers are read by, the API's gateway token and the gateway's
/// edge proof: the header once, not empty, and its SHA-256 digest equal to the expected one. Deliberate break: the
/// helper accepts a second value; red here and in both callers' tests.
/// </summary>
public sealed class PresentedSecretTests
{
    private const string Secret = "the-secret-a-request-presents-0123456789";

    private static readonly byte[] Expected = PresentedSecret.DigestOf(Secret);

    public static TheoryData<string, string[], bool> Presented => new()
    {
        { "the secret once", [Secret], true },
        { "the secret twice", [Secret, Secret], false },
        { "the secret and another value", [Secret, "another"], false },
        { "no value", [], false },
        { "an empty value", [""], false },
        { "another value", ["the-secret-a-request-presents-0123456780"], false },
        { "the secret in another case", [Secret.ToUpperInvariant()], false },
        { "the secret with a space", [Secret + " "], false },
    };

    [Theory]
    [MemberData(nameof(Presented))]
    public void ASecretMatches_OnlyAsOneValueEqualToTheExpectedOne(string kind, string[] values, bool matches)
    {
        PresentedSecret.Matches(new StringValues(values), Expected).Should().Be(matches, kind);
    }

    [Fact]
    public async Task BothCallers_ReadTheSecretByTheSameRule()
    {
        async Task<bool> PassesTheGatewayCheck(StringValues tokens)
        {
            var passed = false;
            var check = new Auth_API.Common.Middleware.GatewayTokenValidationMiddleware(
                _ =>
                {
                    passed = true;
                    return Task.CompletedTask;
                },
                Auth_API.Tests.Helpers.TestRefusalTally.New(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<Auth_API.Common.Middleware.GatewayTokenValidationMiddleware>.Instance);
            var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
            context.Request.Path = "/api/v1/users";
            context.Request.Headers["X-Gateway-Token"] = tokens;
            await check.InvokeAsync(context, Auth_API.Tests.Helpers.TestHelpers.CreateOptions(
                new Auth.Application.Configuration.GatewaySettings { ValidationEnabled = true, ExpectedToken = Secret }));
            return passed;
        }

        var twice = new StringValues([Secret, Secret]);
        var once = new StringValues(Secret);

        (await PassesTheGatewayCheck(once)).Should().BeTrue();
        (await PassesTheGatewayCheck(twice)).Should().BeFalse("the gateway token, sent twice, is no token");
        EdgeProof.FromSecret(Secret)!.IsCarriedBy(once).Should().BeTrue();
        EdgeProof.FromSecret(Secret)!.IsCarriedBy(twice).Should().BeFalse("the edge proof, sent twice, is no proof");
    }
}
