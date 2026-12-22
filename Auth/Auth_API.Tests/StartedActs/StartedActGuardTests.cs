using System.Reflection;
using Auth_API.Common.Filters;
using Auth_API.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

namespace Auth_API.Tests.StartedActs;

/// <summary>
/// OI-341: which actions stop with their caller, read from the controllers themselves, and that nothing goes round
/// <see cref="StartedActFilter"/>. A new exemption is a decision: it fails here until the list names it.
/// </summary>
public sealed class StartedActGuardTests
{
    /// <summary>The actions that stop when their caller leaves, although they are not reads.</summary>
    private static readonly string[] StopWithTheirCaller =
    [
        // Between two people, and each person they reached is complete.
        "UsersController.CreateUsers",
        "UsersController.CreateUsersWithWelcome",
        "RolesController.AssignRoleToUsers",
        "PermissionsController.GrantPermissionToUsers",
        // A long read.
        "AuditLogsController.ExportAuditLogs",
        // Questions, which servers ask again.
        "MachineCredentialChecksController.ValidateApiKey",
        "MachineCredentialChecksController.ValidateWebhookKey",
        "MachineCredentialChecksController.IntrospectToken",
        // Their product is the answer.
        "AuthController.RefreshToken",
        "AuthController.Token",
        "AuthController.Login",
        "TwoFactorController.Verify",
    ];

    private static IEnumerable<Type> Controllers() =>
        typeof(StartedActFilter).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(ControllerBase).IsAssignableFrom(type));

    private static List<MethodInfo> Actions() =>
        Controllers()
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            .Where(method => method.GetCustomAttributes<HttpMethodAttribute>().Any())
            .ToList();

    private static string NameOf(MethodInfo action) => $"{action.ReflectedType!.Name}.{action.Name}";

    /// <remarks>Deliberate breaks, verified red: the mark taken off one action; the mark put on another.</remarks>
    [Fact]
    public void TheActionsThatStopWithTheirCaller_AreTheseTwelve_EachForAReason()
    {
        var actions = Actions();
        var marked = actions.Where(action => action.IsDefined(typeof(StopsWithItsCallerAttribute))).ToList();

        actions.Should().HaveCountGreaterThan(200, "the walk must find the API's actions, or it proves nothing");
        marked.Should().NotBeEmpty();
        marked.Select(NameOf).Should().BeEquivalentTo(StopWithTheirCaller);
        marked.Should().OnlyContain(action => !string.IsNullOrWhiteSpace(action.GetCustomAttribute<StopsWithItsCallerAttribute>()!.Reason));
        marked.Should().NotContain(action => action.GetCustomAttributes<HttpMethodAttribute>().All(verb => verb.HttpMethods.All(name => name == "GET")),
            "a read stops with its caller without being marked");
    }

    /// <summary>
    /// The files that name the request's own token, <c>RequestAborted</c>. Each uses it for a read or a question, or
    /// only speaks of it; none writes with it.
    /// </summary>
    private static readonly string[] NameTheRequestsOwnToken =
    [
        "ApiKeyAuthenticationHandler.cs",
        "WebhookKeyAuthenticationHandler.cs",
        "ClientAssertionPresenceMiddleware.cs",
        "ErrorContractExceptionHandler.cs",
        "PermissionRequirementHandler.cs",
        "FirstPartySessionResultFilter.cs",
        "TokenClientClassificationMiddleware.cs",
        "PasskeysAvailabilityMiddleware.cs",
    ];

    /// <summary>
    /// The filter replaces the token an action receives, so an action that is not a read must receive one: without
    /// the parameter it could only read the request's own. That one is cancelled when the caller leaves, whatever the
    /// filter handed the action, so a new use of it anywhere is a decision: it fails here until the list names it.
    /// </summary>
    /// <remarks>Deliberate break, verified red: a middleware that writes with <c>context.RequestAborted</c>.</remarks>
    [Fact]
    public void EveryActionThatIsNotARead_ReceivesItsToken_AndNothingWritesWithTheRequestsOwn()
    {
        Actions()
            .Where(action => action.GetCustomAttributes<HttpMethodAttribute>().Any(verb => verb.HttpMethods.Any(name => name != "GET")))
            .Where(action => action.GetParameters().All(parameter => parameter.ParameterType != typeof(CancellationToken)))
            .Select(NameOf)
            .Should().BeEmpty("the filter has nothing to replace there");

        ApiSourceScan.ProductionSources()
            .Where(source => source.Source.Contains("RequestAborted", StringComparison.Ordinal))
            .Select(source => Path.GetFileName(source.File))
            .Should().BeEquivalentTo(NameTheRequestsOwnToken);
    }

    /// <summary>
    /// Program.cs registers the filter by the call the real-server test makes, and that call registers it.
    /// </summary>
    /// <remarks>Deliberate breaks, verified red: the call taken out of Program.cs; the call registering nothing.</remarks>
    [Fact]
    public void TheApi_RegistersTheFilter_ByTheCallTheRealServerTestMakes()
    {
        var program = ApiSourceScan.ProductionSources()
            .Single(source => source.File.EndsWith(Path.Combine("Auth_API", "Program.cs"), StringComparison.Ordinal)).Source;
        var controllers = program[program.IndexOf("builder.Services.AddControllers(options =>", StringComparison.Ordinal)..];
        controllers = controllers[..controllers.IndexOf(".AddJsonOptions(", StringComparison.Ordinal)];
        controllers.Should().MatchRegex(@"(?m)^\s*StartedActFilter\.Register\(options\);");

        var options = new MvcOptions();
        StartedActFilter.Register(options);
        options.Filters.OfType<TypeFilterAttribute>().Should().ContainSingle(filter => filter.ImplementationType == typeof(StartedActFilter));
    }
}
