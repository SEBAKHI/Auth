using System.Reflection;
using System.Text.RegularExpressions;
using Auth_API.Common;
using Auth_API.Modules.Authentication.Controllers;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Auth_API.Tests.Configuration;

/// <summary>
/// OI-326 PR A, source-level: how each limiter in both hosts chooses what a request counts on.
/// The behaviour is proved in <see cref="RateLimiting.RateLimitSubjectEndpointTests"/> and
/// <see cref="RateLimiting.RateLimitWideLayerTests"/> on hosts built the same way; these pin that
/// Program.cs and the gateway are built that way, and that every signed-in endpoint was classified.
/// </summary>
public sealed class RateLimitSubjectGuardTests
{
    /// <summary>The API's policies that count the signed-in person where an endpoint requires one.</summary>
    private static readonly string[] CallerPolicyNames =
    [
        "login", "register", "registration-followup", "sign-in-page",
        "passkey-lookup", "external-code", "password-reset", "two-factor-email-code"
    ];

    public static readonly TheoryData<string> CallerPolicies = new(CallerPolicyNames);

    /// <summary>
    /// T-A5: every signed-in endpoint of those policies that counts on its person, and why its
    /// mail, if it sends any, can only reach the caller's own address.
    /// </summary>
    private static readonly Dictionary<string, string> CountedOnThePerson = new()
    {
        ["AuthController.RequestPasswordSetupLink"] = "the link goes to the caller's own address",
        ["AuthController.SendVerificationEmail"] = "the code goes to the caller's own address",
        ["PasskeysController.BeginRegistration"] = "the caller's own passkey; no mail",
        ["PasskeysController.CompleteRegistration"] = "the caller's own passkey; any notice goes to the caller",
        ["PasskeysController.Remove"] = "the caller's own passkey; any notice goes to the caller",
        ["PasskeysController.List"] = "a read of the caller's own passkeys",
        ["PasskeysController.Rename"] = "the caller's own passkey; no mail",
        ["PasskeysController.SendRegistrationEmailCode"] = "the code goes to the caller's own address",
        ["ReauthenticationController.GetOptions"] = "a read of the caller's own methods",
        ["ReauthenticationController.Prove"] = "the caller proves their own credential; no mail",
        ["ReauthenticationController.ProveWithPasskey"] = "the caller proves their own passkey; no mail",
        ["ReauthenticationController.SendEmailCode"] = "the code goes to the caller's own address",
        ["SecretsController.RequestOperationChallenge"] = "the code goes to the requesting administrator's own address",
        ["SecretsController.VerifyOperationChallenge"] = "checks the administrator's own code; no mail",
        ["TwoFactorController.BeginReplacement"] = "the caller's own second factor",
        ["TwoFactorController.ConfirmEmailCode"] = "the caller's own second factor",
        ["TwoFactorController.ConfirmReplacement"] = "the caller's own second factor; any notice goes to the caller",
        ["TwoFactorController.DisableEmailCode"] = "the code goes to the caller's own address",
        ["TwoFactorController.EnableEmailCode"] = "the code goes to the caller's own address",
        ["TwoFactorController.RegenerateRecoveryCodes"] = "the caller's own codes; any notice goes to the caller",
        ["TwoFactorController.SendEmailCode"] = "the code goes to the caller's own address",
        ["TwoFactorController.StepUp"] = "the caller proves their own second factor; no mail",
        ["UsersController.RequestMyAccountDeletion"] = "the caller's own account; mail goes to the caller",
        ["UsersController.SendMyDeletionCode"] = "the code goes to the caller's own address",
    };

    /// <summary>T-A5: signed-in actions that mail another person's address, kept on the address.</summary>
    private static readonly string[] CountedOnTheAddress =
    [
        "UsersController.ResetTwoFactor",
        "UsersController.SendPasswordReset"
    ];

    #region The API

    [Theory]
    [MemberData(nameof(CallerPolicies))]
    public void EachCallerPolicy_CountsItsCaller_UnderItsOwnScope(string policy)
    {
        var body = PolicyBody(ApiProgram(), policy);

        body.Should().MatchRegex(
            $@"^options\.AddPolicy\(""{Regex.Escape(policy)}"", httpContext =>\s*Caller\(httpContext\)\.FixedWindow\(\$""v\{{settingsVersion\(\)\}}:"", wide, ""{Regex.Escape(policy)}"", \(\) => new FixedWindowRateLimiterOptions",
            "the subject decides person or network, and the scope keeps each policy's /48 buckets its own");
    }

    [Fact]
    public void TheApisCaller_IsTheSharedSubject_OnTheResolvedNetwork()
    {
        ApiProgram().Should().MatchRegex(
            @"RateLimitSubject Caller\(HttpContext httpContext\) =>\s*RateLimitSubject\.Caller\(httpContext, RateLimitAddress\.Parse\(ClientIpResolver\.Resolve\(httpContext\)\), CountsOnAddress\);",
            "the address is the resolver's, parsed; the person only where the endpoint requires one");
    }

    /// <summary>S3: no key is built from an address as it was written.</summary>
    [Fact]
    public void NoApiPolicy_KeysTheAddressAsWritten()
    {
        var limiter = ApiLimiterSection();

        // The two process-wide concurrency ceilings (image-upload, public-surface) key on no address.
        limiter.Should().NotContain("RateLimitPartition.GetFixedWindowLimiter(");
        limiter.Should().NotContain("?? \"unknown\"");
        Regex.Matches(limiter, @"ClientIpResolver\.Resolve\(httpContext\)").Count
            .Should().Be(Regex.Matches(limiter, @"RateLimitAddress\.Parse\(ClientIpResolver\.Resolve\(httpContext\)\)").Count)
            .And.BeGreaterThan(0, "every address read for a key is parsed first");
    }

    [Theory]
    [InlineData("token", @"TokenRequestClass\.Of\(httpContext\)\.Partition\(\s*settingsVersion\(\),\s*RateLimitAddress\.Parse\(ClientIpResolver\.Resolve\(httpContext\)\),\s*wide,")]
    [InlineData("app-read", @"ApplicationReadClassificationMiddleware\.Partition\(\s*httpContext,\s*settingsVersion\(\),\s*wide,\s*""app-read"",")]
    [InlineData("apikey-validate", @"ApplicationReadClassificationMiddleware\.Partition\(\s*httpContext,\s*settingsVersion\(\),\s*wide,\s*""apikey-validate"",")]
    public void TheSelfClassifyingPolicies_KeepTheirLogic_OnTheNetwork(string policy, string call)
    {
        PolicyBody(ApiProgram(), policy).Should().MatchRegex(call);
    }

    [Fact]
    public void TheSelfClassifyingPartitions_CountTheParsedNetwork()
    {
        var tokenClass = ReadSource("Auth_API", "Common", "RateLimiting", "TokenRequestClass.cs");
        tokenClass.Should().Contain("RateLimitSubject.Address(clientAddress).FixedWindow($\"v{settingsVersion}:\", wide, Scope,");
        tokenClass.Should().Contain("private const string Scope = \"token\";");

        var applicationRead = ReadSource("Auth_API", "Common", "Middleware", "ApplicationReadClassificationMiddleware.cs");
        applicationRead.Should().Contain("RateLimitSubject.Address(RateLimitAddress.Parse(ClientIpResolver.Resolve(context)))");
        applicationRead.Should().NotContain("ClientIpResolver.Resolve(context) ?? ");

        var botFallback = ReadSource("Auth_API", "Common", "RateLimiting", "BotFallbackLimiter.cs");
        botFallback.Should().Contain("RateLimitSubject.Address(address).FixedWindow(");
        botFallback.Should().Contain("_limiter.AttemptAcquire(RateLimitAddress.Parse(clientIp))");
    }

    /// <summary>T-A5: Program.cs keeps exactly the classified list.</summary>
    [Fact]
    public void TheActionsThatMailAnotherAddress_AreExactlyTheClassifiedOnes()
    {
        var program = ApiProgram();
        var start = program.IndexOf("var mailsAnotherAddress = new HashSet<(Type Controller, string Action)>", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0);
        var list = program[start..program.IndexOf("};", start, StringComparison.Ordinal)];

        Regex.Matches(list, @"\(typeof\((?<controller>\w+)\), nameof\(\k<controller>\.(?<action>\w+)\)\)")
            .Select(match => $"{match.Groups["controller"].Value}.{match.Groups["action"].Value}")
            .Should().BeEquivalentTo(CountedOnTheAddress);

        program.Should().MatchRegex(
            @"bool CountsOnAddress\(Endpoint endpoint\) =>\s*endpoint\.Metadata\.GetMetadata<ControllerActionDescriptor>\(\) is \{ \} action\s*&& mailsAnotherAddress\.Contains\(\(action\.ControllerTypeInfo\.AsType\(\), action\.MethodInfo\.Name\)\);");
    }

    /// <summary>
    /// T-A5: a new signed-in endpoint on one of these policies fails here until someone decides
    /// whether its mail can reach another person's address.
    /// </summary>
    [Fact]
    public void EverySignedInEndpointOfACallerPolicy_IsClassified()
    {
        var policies = CallerPolicyNames.ToHashSet(StringComparer.Ordinal);

        var signedIn = ActionsOf(policies)
            .Where(action => RequiresAPerson(action.Controller, action.Method))
            .Select(action => $"{action.Controller.Name}.{action.Method.Name}")
            .ToList();

        signedIn.Should().HaveCountGreaterThan(0);
        signedIn.Should().BeEquivalentTo(CountedOnThePerson.Keys.Concat(CountedOnTheAddress),
            "each signed-in endpoint either counts on its person (its mail reaches only the caller) or mails another address");
    }

    /// <summary>
    /// The classification above sees MVC actions only. A minimal endpoint on one of the caller
    /// policies would count per person without being classified; today the only ones name the
    /// process-wide public-surface ceiling.
    /// </summary>
    [Fact]
    public void NoMinimalEndpoint_OptsIntoACallerPolicy()
    {
        var separator = Path.DirectorySeparatorChar;
        var policies = Directory.GetFiles(Path.Combine(SolutionDirectory(), "Auth_API"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{separator}obj{separator}", StringComparison.Ordinal)
                && !file.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .SelectMany(file => Regex.Matches(File.ReadAllText(file), @"RequireRateLimiting\((?<policy>[^)]*)\)")
                .Select(match => match.Groups["policy"].Value))
            .ToList();

        policies.Should().NotBeEmpty().And.OnlyContain(policy => policy == "\"public-surface\"");
    }

    /// <summary>
    /// S1: these find their person in the handler, from the sign-in session's cookie, so the
    /// endpoint does not say it requires one. They stay on the address (the identity cookie is PR D).
    /// </summary>
    [Theory]
    [InlineData(nameof(AuthController.ConfirmEndSession))]
    [InlineData(nameof(AuthController.GetDelegationConsent))]
    [InlineData(nameof(AuthController.GrantDelegationConsent))]
    [InlineData(nameof(AuthController.GetOrganizationSetup))]
    [InlineData(nameof(AuthController.SetUpOrganization))]
    public void TheEndpointsThatFindTheirPersonInTheHandler_CountOnTheAddress(string action)
    {
        var method = typeof(AuthController).GetMethod(action)!;

        method.GetCustomAttribute<EnableRateLimitingAttribute>().Should().NotBeNull();
        RequiresAPerson(typeof(AuthController), method).Should().BeFalse(
            "nothing on the endpoint requires a person, so the limiter counts its address");
    }

    #endregion

    #region The gateway

    /// <summary>T-A6.</summary>
    [Fact]
    public void TheGatewaysClientId_IsTheNormalizedNetwork()
    {
        var program = GatewayProgram();

        program.Should().MatchRegex(
            @"static RateLimitAddress ClientId\(HttpContext context\) =>\s*RateLimitAddress\.From\(context\.Connection\.RemoteIpAddress\);",
            "the socket's address, as an IPv4 address or an IPv6 /64, never as written");

        var limiter = GatewayLimiterSection();
        limiter.Should().NotContain("RemoteIpAddress?.ToString()", "an address as written would be a key of its own");
        limiter.Should().NotContain("RemoteIpAddress}", "an address as written would be a key of its own");
    }

    /// <summary>T-A6: every bucket at the edge, the global one included, counts the network and its /48.</summary>
    [Fact]
    public void EveryGatewayBucket_CountsTheNetwork_AndItsSlash48_UnderItsOwnScope()
    {
        var limiter = GatewayLimiterSection();
        limiter.Should().NotContain("RateLimitPartition.GetFixedWindowLimiter(");

        var program = GatewayProgram();
        var global = program[program.IndexOf("var globalLimiter = ", StringComparison.Ordinal)..program.IndexOf("options.GlobalLimiter = globalLimiter;", StringComparison.Ordinal)];
        Buckets(global).Should().Equal("global");

        var policies = Regex.Matches(program, @"options\.AddPolicy\(""(?<name>[^""]+)""").Select(match => match.Groups["name"].Value).ToList();
        policies.Should().HaveCountGreaterThan(0);
        foreach (var policy in policies)
        {
            Buckets(PolicyBody(program, policy)).Should().NotBeEmpty().And.OnlyContain(scope => scope == policy,
                "the {0} policy's /48 buckets are its own", policy);
        }

        Buckets(PolicyBody(program, "token")).Should().HaveCount(2, "the plain and the assertion-bearing buckets, each layered");
    }

    #endregion

    #region T-A7: no window or queue moved

    [Fact]
    public void NoQueueChanged()
    {
        var gateway = GatewayProgram();
        PolicyBody(gateway, "api").Should().Contain("QueueLimit = 10");
        foreach (var policy in new[] { "auth", "token", "register", "registration-followup", "app-read", "passkey-lookup", "admin" })
        {
            Regex.Matches(PolicyBody(gateway, policy), @"QueueLimit = (?<value>\w+)").Select(match => match.Groups["value"].Value)
                .Should().NotBeEmpty().And.OnlyContain(value => value == "0", "the {0} policy queues nothing", policy);
        }

        var global = gateway[gateway.IndexOf("var globalLimiter = ", StringComparison.Ordinal)..gateway.IndexOf("options.GlobalLimiter = globalLimiter;", StringComparison.Ordinal)];
        global.Should().Contain("QueueLimit = limits.GlobalQueueLimit").And.Contain("QueueProcessingOrder = QueueProcessingOrder.OldestFirst");

        foreach (var policy in CallerPolicyNames)
        {
            PolicyBody(ApiProgram(), policy).Should().Contain("QueueLimit = 0");
        }
    }

    #endregion

    #region Helpers

    /// <summary>The scopes of every bucket built in <paramref name="body"/>.</summary>
    private static List<string> Buckets(string body) =>
        Regex.Matches(body, @"RateLimitSubject\.Address\(ClientId\(context\)\)\.FixedWindow\(\s*\$""v\{SettingsVersion\(context\)\}:(assertion:)?"",\s*wide,\s*""(?<scope>[^""]+)"",")
            .Select(match => match.Groups["scope"].Value)
            .ToList();

    private static IEnumerable<(Type Controller, MethodInfo Method)> ActionsOf(IReadOnlySet<string> policies) =>
        typeof(ClientIpResolver).Assembly.GetTypes()
            .Where(type => typeof(ControllerBase).IsAssignableFrom(type) && !type.IsAbstract)
            .SelectMany(type => type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
                .Select(method => (Controller: type, Method: method)))
            .Where(action => (action.Method.GetCustomAttribute<EnableRateLimitingAttribute>()
                    ?? action.Controller.GetCustomAttribute<EnableRateLimitingAttribute>())?.PolicyName is { } policy
                && policies.Contains(policy));

    /// <summary>The rule the subject applies, read from the attributes MVC turns into endpoint metadata.</summary>
    private static bool RequiresAPerson(Type controller, MethodInfo method)
    {
        var attributes = controller.GetCustomAttributes(inherit: true).Concat(method.GetCustomAttributes(inherit: true)).ToList();
        var authorize = attributes.OfType<IAuthorizeData>().ToList();
        return !attributes.OfType<IAllowAnonymous>().Any()
            && authorize.Count > 0
            && authorize.All(data => string.IsNullOrWhiteSpace(data.AuthenticationSchemes)
                || data.AuthenticationSchemes == JwtBearerDefaults.AuthenticationScheme);
    }

    /// <summary>One policy's registration: from its AddPolicy to the next, or to the rejection handler.</summary>
    private static string PolicyBody(string program, string policy)
    {
        var start = program.IndexOf($"options.AddPolicy(\"{policy}\"", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, "the {0} policy must be registered", policy);
        var ends = new[]
        {
            program.IndexOf("options.AddPolicy(", start + 1, StringComparison.Ordinal),
            program.IndexOf("options.OnRejected", start + 1, StringComparison.Ordinal)
        }.Where(index => index > 0);
        return program[start..ends.Min()];
    }

    private static string ApiLimiterSection()
    {
        var program = ApiProgram();
        var start = program.IndexOf("builder.Services.AddRateLimiter(", StringComparison.Ordinal);
        return program[start..program.IndexOf("options.OnRejected", start, StringComparison.Ordinal)];
    }

    private static string GatewayLimiterSection()
    {
        var program = GatewayProgram();
        var start = program.IndexOf("builder.Services.AddRateLimiter(", StringComparison.Ordinal);
        return program[start..program.IndexOf("options.OnRejected", start, StringComparison.Ordinal)];
    }

    private static string ApiProgram() => ReadSource("Auth_API", "Program.cs");

    private static string GatewayProgram() => ReadSource("API_Gateway", "Program.cs");

    private static string ReadSource(params string[] relativeParts)
        => File.ReadAllText(Path.Combine(SolutionDirectory(), Path.Combine(relativeParts))).Replace("\r\n", "\n");

    private static string SolutionDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Auth.sln")))
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull("the tests must run from inside the solution tree");
        return directory!.FullName;
    }

    #endregion
}
