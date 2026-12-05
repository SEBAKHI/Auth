using System.Text.RegularExpressions;
using Auth.Application.Common;
using Auth.Application.Features.Authentication.TokenExchange;
using Auth.Application.Interfaces;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Tests.Infrastructure;

namespace Auth_API.Tests.ApplicationManagement.DefaultMemberRole;

/// <summary>
/// OI-293 P3, review F3: both entry paths, the authorization code exchange and the token
/// exchange, now take the default-role granter, which takes the grant repository and the
/// shared role check. A missing registration shows at no startup: the container builds, and
/// every code exchange and every token exchange then fails with 500. No test host exists to
/// resolve them (D8), so this reads the API's own registrations, as
/// <c>SecondFactorRegistrationGuardTests</c> does.
/// </summary>
/// <remarks>
/// Deliberate break: delete the granter's registration from <c>Program.cs</c>; the registration
/// test turns red.
/// </remarks>
public class DefaultMemberRoleRegistrationGuardTests
{
    private static string ProgramSource() =>
        File.ReadAllText(Path.Combine(ApiSourceScan.SolutionDirectory(), "Auth_API", "Program.cs"));

    [Theory]
    [InlineData(@"AddScoped<IApplicationDefaultRoleGrantRepository, ApplicationDefaultRoleGrantRepository>\(\)")]
    [InlineData(@"AddScoped<(Auth\.Application\.Common\.)?ApplicationRoleUsabilityCheck>\(\)")]
    [InlineData(@"AddScoped<(Auth\.Application\.Interfaces\.)?IDefaultMemberRoleGranter, (Auth\.Application\.Common\.)?DefaultMemberRoleGranter>\(\)")]
    public void TheGranterAndWhatItTakes_AreEachRegisteredOnce_PerRequest(string registration)
    {
        Regex.Matches(ProgramSource(), registration).Count.Should().Be(1,
            "the grant at entry resolves it on every code exchange and token exchange");
    }

    [Theory]
    [InlineData(typeof(ExchangeAuthorizationCodeCommandHandler))]
    [InlineData(typeof(TokenExchangeCommandHandler))]
    public void BothEntryPaths_TakeTheGranter(Type handler)
    {
        // Ties the guard to the reason for it: drop the granter from a handler and the
        // registrations above may go with it, so this says which handlers need them.
        handler.GetConstructors().Should().ContainSingle().Which.GetParameters()
            .Select(parameter => parameter.ParameterType)
            .Should().Contain(typeof(IDefaultMemberRoleGranter));
        typeof(DefaultMemberRoleGranter).GetConstructors().Should().ContainSingle().Which.GetParameters()
            .Select(parameter => parameter.ParameterType)
            .Should().Contain(new[] { typeof(IApplicationDefaultRoleGrantRepository), typeof(ApplicationRoleUsabilityCheck) });
    }
}
