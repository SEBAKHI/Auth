using System.Text.RegularExpressions;
using Auth_API.Common.RateLimiting;

namespace Auth_API.Tests.Configuration;

/// <summary>
/// OI-326 PR A, source-level: how each limiter in both hosts chooses what a request counts on.
/// The behaviour is proved in <see cref="RateLimiting.RateLimitSubjectEndpointTests"/>,
/// <see cref="RateLimiting.RateLimitWideLayerTests"/> and the classification of the built
/// endpoints in <see cref="RateLimiting.RateLimitSubjectMvcMetadataTests"/>; these pin that both
/// Program.cs files are built that way.
/// </summary>
public sealed class RateLimitSubjectGuardTests
{
    /// <summary>The API's policies that count the signed-in person where an endpoint requires one.</summary>
    private static readonly string[] CallerPolicyNames = RateLimiting.RateLimitSubjectMvcMetadataTests.CallerPolicies;

    public static readonly TheoryData<string> CallerPolicies = new(CallerPolicyNames);

    #region The API

    [Theory]
    [MemberData(nameof(CallerPolicies))]
    public void EachCallerPolicy_CountsItsCaller_UnderItsOwnScope(string policy)
    {
        var body = PolicyBody(ApiProgram(), policy);

        // OI-326 B1: "login" first lets the sign-in allowance's decision stand for an anonymous
        // attempt (TheLoginPolicy_DefersToTheSignInAllowance_ThenCountsItsCaller), and B2 does the
        // same for the passkey lookup's allowance; every other request each counts on its caller,
        // as each caller policy does.
        var allowanceFirst = policy switch
        {
            "login" => @"SignInAdmission\.Of\(httpContext\) is \{ \} signIn\s*\? signIn\.Partition\(settingsVersion\(\)\)\s*:\s*",
            "passkey-lookup" => @"PasskeyLookupAdmission\.Of\(httpContext\) is \{ \} lookup\s*\? lookup\.Partition\(settingsVersion\(\)\)\s*:\s*",
            _ => "",
        };
        body.Should().MatchRegex(
            $@"^options\.AddPolicy\(""{Regex.Escape(policy)}"", httpContext =>\s*{allowanceFirst}Caller\(httpContext\)\.FixedWindow\(\$""v\{{settingsVersion\(\)\}}:"", wide, ""{Regex.Escape(policy)}"", \(\) => new FixedWindowRateLimiterOptions",
            "the subject decides person or network, and the scope keeps each policy's /48 buckets its own");
    }

    /// <summary>
    /// OI-326 B1: the sign-in allowance reserves before the limiter, on the anonymous endpoints of
    /// "login" only, and the policy lets its decision stand there; the token classification stays
    /// immediately before the limiter.
    /// </summary>
    [Fact]
    public void TheLoginPolicy_DefersToTheSignInAllowance_ThenCountsItsCaller()
    {
        var program = ApiProgram();

        PolicyBody(program, "login").Should().Contain("SignInAdmission.Of(httpContext) is { } signIn");
        program.Should().MatchRegex(
            @"app\.UseMiddleware<SignInAllowanceMiddleware>\(\);\s*app\.UseMiddleware<PasskeyLookupAllowanceMiddleware>\(\);\s*app\.UseMiddleware<ApplicationReadClassificationMiddleware>\(\);\s*app\.UseMiddleware<TokenClientClassificationMiddleware>\(\);\s*app\.UseRateLimiter\(\);",
            "the place is taken before the limiter reads the decision");
        program.Should().Contain("options.Filters.Add<SignInAllowanceResultFilter>(SignInAllowanceResultFilter.FilterOrder);",
            "a refusal decided inside a handler is answered as the limiter answers");
        program.Should().Contain("builder.Services.AddSingleton(_ => new SignInFailureBudget(() => settingsVersion(), LoginAllowance));")
            .And.Contain("builder.Services.AddSingleton(_ => new SignInSuccessWindows(() => settingsVersion(), LoginAllowance));");

        // No test runs Program.cs: without these, every handler that marks a success fails to resolve.
        program.Should().Contain("builder.Services.AddScoped<SignInAttemptContext>();")
            .And.Contain("builder.Services.AddScoped<ISignInAllowance>(sp => sp.GetRequiredService<SignInAttemptContext>());")
            .And.Contain("builder.Services.AddScoped<ISignInAllowanceBotCheck>(sp => sp.GetRequiredService<SignInAttemptContext>());",
                "the handlers and the bot check share the request's one context, which the middleware and the filter read");
    }

    /// <summary>
    /// OI-326 B2: the passkey lookup's allowance takes its place before the limiter, and the
    /// policy lets its decision stand; the lookup names the account it asked about, and a sign-in
    /// of that account gives the place back, through the request's one context.
    /// </summary>
    [Fact]
    public void ThePasskeyLookupPolicy_DefersToTheLookupAllowance_ThenCountsItsCaller()
    {
        var program = ApiProgram();

        PolicyBody(program, "passkey-lookup").Should().Contain("PasskeyLookupAdmission.Of(httpContext) is { } lookup");
        // Its numbers are the policy's own two settings, read once per reservation.
        program.Should().MatchRegex(
            @"FixedWindowBudget PasskeyLookupAllowanceNumbers\(\) => new\(\s*builder\.Configuration\.GetValue\(""RateLimiting:PasskeyLookupPermitLimit"", 20\),\s*builder\.Configuration\.GetValue\(""RateLimiting:PasskeyLookupWindowSeconds"", 60\)\);");
        // No test runs Program.cs: without these, the lookup's handler and the sign-in context fail to resolve.
        program.Should().Contain("builder.Services.AddSingleton(_ => new PasskeyLookupAllowance(() => settingsVersion(), PasskeyLookupAllowanceNumbers));")
            .And.Contain("builder.Services.AddScoped<PasskeyLookupContext>();")
            .And.Contain("builder.Services.AddScoped<IPasskeyLookupAllowance>(sp => sp.GetRequiredService<PasskeyLookupContext>());",
                "the handler names the account to the context that holds the request's place");
    }

    /// <summary>
    /// Review round 2 (R2-8): R1's window (the "authorize" policy's until OI-326 PR E) is the pending
    /// request's lifetime as the identity provider's settings read it and clamp it, never a number of its own.
    /// </summary>
    [Fact]
    public void TheAuthorizePolicy_ReadsTheRequestLifetime_AsTheSettingsDo()
    {
        ApiProgram().Should().MatchRegex(
            @"TimeSpan AuthorizationRequestLifetime\(\) => new IdentityProviderSettings\s*\{\s*AuthorizationRequestLifetimeMinutes = builder\.Configuration\.GetValue\(\s*\$""\{IdentityProviderSettings\.SectionName\}:\{nameof\(IdentityProviderSettings\.AuthorizationRequestLifetimeMinutes\)\}"",\s*new IdentityProviderSettings\(\)\.AuthorizationRequestLifetimeMinutes\)\s*\}\.AuthorizationRequestLifetime;");
    }

    /// <summary>
    /// Review of #233 (R2-1): R1's number, the code budget, the memory of full partitions and the limits, as
    /// Program.cs registers them. No test runs Program.cs, and the test host registers these by hand: the budget
    /// or the memory registered scoped would be a fresh one in every request, which never refuses a code and
    /// never remembers a full partition, and every test would still pass. Since R2-10 the budget is sized by the
    /// login numbers, and wiring it back to R1's is red too.
    /// </summary>
    [Fact]
    public void TheAuthorizationRequestLimits_AreRegisteredAsTheyMustBe()
    {
        var program = ApiProgram();

        program.Should().Contain(
            "FixedWindowBudget AuthorizationRequestNumbers() => AuthorizationRequestCeiling.For(LoginAllowance(), AuthorizationRequestLifetime());",
            "R1's number: the login policy's permits for each of its windows in a request's lifetime, read when it is used");
        program.Should().MatchRegex(
            @"builder\.Services\.AddSingleton\(sp => new AuthorizationCodeBudget\(\s*\(\) => settingsVersion\(\), LoginAllowance, sp\.GetRequiredService<TimeProvider>\(\)\)\);",
            "one code budget in each instance, at the login policy's numbers (owner, row 487): scoped, every request would find a whole one, and at R1's a page on another site would refuse a person's codes for a request's lifetime");
        program.Should().Contain(
            "builder.Services.AddSingleton(_ => new FullPendingPartitions(LoginAllowance));",
            "one memory of full partitions in each instance, for one login window: scoped, it would remember nothing");
        program.Should().MatchRegex(
            @"builder\.Services\.AddScoped\(sp => new AuthorizationRequestLimits\(\s*sp\.GetRequiredService<IHttpContextAccessor>\(\), sp\.GetRequiredService<AuthorizationCodeBudget>\(\), AuthorizationRequestNumbers,\s*sp\.GetRequiredService<FullPendingPartitions>\(\)\)\);",
            "the limits are the request's own: they read its address and the barrier's class");
        program.Should().Contain(
            "builder.Services.AddScoped<IAuthorizationRequestLimits>(sp => sp.GetRequiredService<AuthorizationRequestLimits>());",
            "the handler and the result filter share the request's one limits, which hold its refusal");
    }

    /// <summary>
    /// Review round 3 (R2-10, D4 (b)): a key's excuse from its /48 is sized from the live token
    /// settings, as the token service reads them, never from a number of its own.
    /// </summary>
    [Fact]
    public void TheTokenExcuse_IsSizedFromTheLiveTokenSettings()
    {
        ApiProgram().Should().MatchRegex(
            @"var tokens = services\.GetRequiredService<IOptionsMonitor<JwtSettings>>\(\);\s*return new TokenAssertionFailureBudget\([^;]*excuseLifetime: \(\) => TokenAssertionFailureBudget\.ExcuseLifetime\(tokens\.CurrentValue\)\);");
    }

    [Fact]
    public void TheApisCaller_IsTheSharedSubject_OnTheResolvedNetwork()
    {
        ApiProgram().Should().MatchRegex(
            @"RateLimitSubject Caller\(HttpContext httpContext\) =>\s*RateLimitSubject\.Caller\(httpContext, RateLimitAddress\.Parse\(httpContext\.ResolveClientAddress\(\)\.Address\)\);",
            "the address is the resolver's, parsed; the person only where the endpoint requires one");
    }

    /// <summary>S3: no key is built from an address as it was written.</summary>
    [Fact]
    public void NoApiPolicy_KeysTheAddressAsWritten()
    {
        var limiter = ApiLimiterSection();

        // The process's own concurrency ceilings (image-upload, public-surface) key on no address.
        limiter.Should().NotContain("RateLimitPartition.GetFixedWindowLimiter(");
        limiter.Should().NotContain("?? \"unknown\"");
        Regex.Matches(limiter, @"httpContext\.ResolveClientAddress\(\)\.Address").Count
            .Should().Be(Regex.Matches(limiter, @"RateLimitAddress\.Parse\(httpContext\.ResolveClientAddress\(\)\.Address\)").Count)
            .And.BeGreaterThan(0, "every address read for a key is parsed first");
    }

    [Theory]
    [InlineData("token", @"TokenRequestClass\.Of\(httpContext\)\.Partition\(\s*settingsVersion\(\),\s*RateLimitAddress\.Parse\(httpContext\.ResolveClientAddress\(\)\.Address\),\s*wide,\s*""token"",")]
    [InlineData("app-read", @"ApplicationReadClassificationMiddleware\.Partition\(\s*httpContext,\s*settingsVersion\(\),\s*wide,\s*""app-read"",")]
    [InlineData("apikey-validate", @"ApplicationReadClassificationMiddleware\.Partition\(\s*httpContext,\s*settingsVersion\(\),\s*wide,\s*""apikey-validate"",")]
    public void TheSelfClassifyingPolicies_KeepTheirLogic_OnTheNetwork_UnderTheirOwnScope(string policy, string call)
    {
        PolicyBody(ApiProgram(), policy).Should().MatchRegex(call);
    }

    /// <summary>
    /// The classifiers keep their logic; the address part is the parsed network, with its /48
    /// under the scope the policy passes (F4 for app-read and apikey-validate).
    /// </summary>
    [Fact]
    public void TheSelfClassifyingPartitions_CountTheParsedNetwork_WithItsSlash48()
    {
        var tokenClass = ReadSource("Auth_API", "Common", "RateLimiting", "TokenRequestClass.cs");
        tokenClass.Should().MatchRegex(
            @"RateLimitSubject\.Address\(clientAddress\)\.FixedWindow\(\s*BrowserRequestBarrier\.PartitionPrefix\(\$""v\{settingsVersion\}:"", apart\), wide, scope,",
            "a token request counted on its address counts in the partition the barrier counts it apart in, if any (OI-326 B3, round 3)");
        tokenClass.Should().MatchRegex(
            @"RateLimitSubject\.Person\(person\)\.FixedWindow\(\s*BrowserRequestBarrier\.PartitionPrefix\(\$""v\{settingsVersion\}:"", apart\), wide, scope, \(\) => perAddress\(\)\.Options\(\)\)",
            "a token request counted on the person its rate-limit identity names counts in the barrier's partition too, at the address's numbers (OI-326 PR D)");

        var applicationRead = ReadSource("Auth_API", "Common", "Middleware", "ApplicationReadClassificationMiddleware.cs");
        applicationRead.Should().Contain("RateLimitSubject.Address(RateLimitAddress.Parse(context.ResolveClientAddress().Address))");
        applicationRead.Should().NotContain("ResolveClientAddress().Address ?? ");
        applicationRead.Should().NotContain("RateLimitPartition.GetFixedWindowLimiter(", "both partitions are the network's, with its /48");
        Regex.Matches(applicationRead, @"address\.FixedWindow\(\s*\$""v\{settingsVersion\}[^""]*"", wide, scope,").Count
            .Should().Be(2, "the application's partition at an address and the address's own, each with its /48");

        var botFallback = ReadSource("Auth_API", "Common", "RateLimiting", "BotFallbackLimiter.cs");
        botFallback.Should().Contain("RateLimitSubject.Address(address).FixedWindow(");
        botFallback.Should().Contain("_limiter.AttemptAcquire(RateLimitAddress.Parse(clientIp))");
    }

    /// <summary>
    /// F1: the token endpoint's failure allowance is charged on the parsed network, and a key's
    /// excuse from the /48 (D4 (b)) is recorded and read on that same network.
    /// </summary>
    [Fact]
    public void TheTokenFailureAllowance_IsChargedOnTheParsedNetwork()
    {
        var middleware = ReadSource("Auth_API", "Common", "Middleware", "TokenClientClassificationMiddleware.cs");
        middleware.Should().Contain("var address = context.ResolveClientAddress().Address;");
        middleware.Should().Contain("var network = RateLimitAddress.Parse(address);");
        middleware.Should().Contain("_failures.TryReserve(network, claimedKeyId)");
        middleware.Should().Contain("_failures.Verified(network, claimedKeyId)");
        middleware.Should().NotContain("ResolveClientAddress().Address ?? ");

        var budget = ReadSource("Auth_API", "Common", "RateLimiting", "TokenAssertionFailureBudget.cs");
        budget.Should().Contain("public Reservation? TryReserve(RateLimitAddress clientAddress, string? claimedKeyId = null)");
        budget.Should().Contain("public void Verified(RateLimitAddress clientAddress, string keyId)");
        budget.Should().Contain("RateLimitWideLayer.PermitsFor(");
    }

    /// <summary>
    /// The person rule reads the schemes an <c>[Authorize]</c> attribute names. A named
    /// authorization policy could name schemes of its own, so the API registers none, and no
    /// attribute names a policy directly (F7); the permission policies the provider builds are
    /// checked in <see cref="RateLimiting.RateLimitSubjectMvcMetadataTests"/>.
    /// </summary>
    [Fact]
    public void TheApi_RegistersNoNamedAuthorizationPolicy()
    {
        ApiProgram().Should().Contain("builder.Services.AddAuthorization();");

        var sources = ApiSources().Select(File.ReadAllText).ToList();
        sources.Should().HaveCountGreaterThan(0);
        sources.Should().NotContain(source => source.Contains("AddAuthorization(options", StringComparison.Ordinal)
            || source.Contains("AddAuthorizationBuilder(", StringComparison.Ordinal)
            || source.Contains("AddAuthenticationSchemes(", StringComparison.Ordinal)
            || Regex.IsMatch(source, @"\[Authorize\([^\]]*Policy\s*="));
    }

    /// <summary>
    /// The classification reads the endpoints <see cref="RateLimiting.RateLimitSubjectMvcMetadataTests"/>
    /// builds: every controller's, and the health probes (F7). Program.cs maps nothing else, so no
    /// endpoint can opt into a caller policy where the classification does not see it. The OpenAPI
    /// document is mapped in Development only and carries no limiter.
    /// </summary>
    [Fact]
    public void TheApi_MapsEndpointsOnlyWhereTheClassificationBuildsThem()
    {
        Regex.Matches(ApiProgram(), @"\bapp\.(?<call>Map\w*|UseEndpoints)\(")
            .Select(match => match.Groups["call"].Value)
            .Should().BeEquivalentTo(["MapOpenApi", "MapHealthProbes", "MapControllers"],
                "an endpoint mapped elsewhere belongs in HealthProbeEndpoints or a mapper the classification test builds");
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

    /// <summary>
    /// T-A6, and since OI-326 PR C T-G3: every bucket at the edge counts under its own scope, with the
    /// barrier's partition. The global bucket, auth, api and admin count the caller (a verified person
    /// on their own partition, else the network and its /48), and since PR D so does the token policy's
    /// plain bucket on the rate-limit identity's endpoints (review of #231, R2-9); the others count the network
    /// and its /48. Only auth and api leave a request without a person to the global bucket (Q4), authorize and
    /// its resume included since PR E. The global bucket and the auth, token, api and admin policies are built by
    /// GatewayPartitions, whose builders the tests run (R2-7): their bodies are read there.
    /// </summary>
    [Fact]
    public void EveryGatewayBucket_CountsItsSubject_UnderItsOwnScope()
    {
        var limiter = GatewayLimiterSection();
        var partitions = Gateway.GatewayLimiterSource.Partitions;
        limiter.Should().NotContain("RateLimitPartition.GetFixedWindowLimiter(");
        partitions.Should().NotContain("RateLimitPartition.GetFixedWindowLimiter(");

        var program = GatewayProgram();
        program.Should().MatchRegex(Gateway.GatewayLimiterSource.Wiring("var globalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>", "Global"));
        var global = Gateway.GatewayLimiterSource.Builder("Global");
        Buckets(global).Should().Equal([("global", true, true)],
            "one bucket, which counts the caller (Q1) and counts apart what the browser request barrier lets through apart (OI-326 B3)");
        var countCallers = new[] { "auth", "api", "admin" };
        var builders = new Dictionary<string, string> { ["auth"] = "Auth", ["token"] = "Token", ["api"] = "Api", ["admin"] = "Admin" };
        var leaveToGlobal = new Dictionary<string, string>
        {
            ["auth"] = @"if \(caller\.LeftToTheGlobalBucket\)\s*\{\s*return RateLimitPartition\.GetNoLimiter\(""auth""\);\s*\}",
            ["api"] = @"if \(caller\.LeftToTheGlobalBucket\)\s*\{\s*return RateLimitPartition\.GetNoLimiter\(""api""\);\s*\}",
        };

        var policies = Regex.Matches(program, @"options\.AddPolicy\(""(?<name>[^""]+)""").Select(match => match.Groups["name"].Value).ToList();
        policies.Should().HaveCountGreaterThan(0);
        var buckets = Buckets(global).Count;
        foreach (var policy in policies)
        {
            string body;
            if (builders.TryGetValue(policy, out var builder))
            {
                program.Should().MatchRegex(Gateway.GatewayLimiterSource.Wiring($"options.AddPolicy(\"{policy}\", context =>", builder),
                    "the {0} policy is the builder the tests run", policy);
                body = Gateway.GatewayLimiterSource.Builder(builder);
            }
            else
            {
                body = PolicyBody(program, policy);
            }

            var own = Buckets(body);
            own.Should().NotBeEmpty().And.OnlyContain(bucket => bucket.Scope == policy,
                "the {0} policy's /48 buckets are its own", policy);
            own.Should().OnlyContain(bucket => bucket.Apart,
                "every bucket of the {0} policy counts apart what the browser request barrier lets through apart (OI-326 B3, round 3)", policy);
            if (policy == "token")
            {
                // OI-326 PR D: its assertion-bearing bucket counts the network; its plain bucket counts the caller
                // on the identity's endpoints only (review of #231, R2-9), the person a verified rate-limit identity
                // names on GET end-session, the refresh and the cookie sign-out, and the network anywhere else.
                own.Select(bucket => bucket.CountsCaller).Should().Equal([false, true],
                    "the token policy's assertion bucket counts the network and its plain bucket the caller (OI-326 PR D)");
                body.Should().MatchRegex(
                    @"var subject = RateLimitIdentity\.IsReadOn\(context\.Request\)\s*\?\s*GatewayCaller\.Of\(context\)\.Subject\(client\)\s*:\s*RateLimitSubject\.Address\(client\);",
                    "the plain bucket takes a person only on the identity's endpoints (R2-9)");
            }
            else
            {
                own.Should().OnlyContain(bucket => bucket.CountsCaller == countCallers.Contains(policy),
                    "the {0} policy counts {1} (OI-326 PR C)", policy, countCallers.Contains(policy) ? "the caller" : "the network");
            }
            if (leaveToGlobal.TryGetValue(policy, out var branch))
            {
                body.Should().Contain("var caller = GatewayCaller.Of(context);").And.MatchRegex(branch,
                    "{0} leaves a request without a person to the global bucket (Q4)", policy);
            }
            else
            {
                body.Should().NotContain("GetNoLimiter", "only auth and api leave a request to the global bucket (Q4)");
            }

            buckets += own.Count;
        }

        Buckets(Gateway.GatewayLimiterSource.Builder("Auth")).Should().Equal([("auth", true, true)],
            "one bucket, which counts what the barrier lets through apart in its own partition (OI-326 B3)");

        Buckets(Gateway.GatewayLimiterSource.Builder("Token")).Should().HaveCount(2, "the plain and the assertion-bearing buckets, each layered");
        (Regex.Matches(limiter, @"\.FixedWindow\(").Count + Regex.Matches(partitions, @"\.FixedWindow\(").Count).Should().Be(buckets,
            "every bucket the limiter and its builders build is one this guard reads, so none escapes it");
    }

    #endregion

    #region Both hosts

    /// <summary>F8: each host's /48 layer is disposed when the host stops.</summary>
    [Theory]
    [InlineData("Auth_API")]
    [InlineData("API_Gateway")]
    public void EachHost_DisposesItsSlash48Layer(string project)
    {
        var program = ReadSource(project, "Program.cs");

        program.Should().Contain("var rateLimitWideLayer = new RateLimitWideLayer();");
        program.Should().Contain("app.Lifetime.ApplicationStopped.Register(rateLimitWideLayer.Dispose);");
        program.Should().NotContain("var wide = new RateLimitWideLayer();", "the layer the policies use is the one the host disposes");
    }

    /// <summary>
    /// F5: both hosts log the network a refusal counted on, the same string at each, and a refusal
    /// by the /48 layer names that layer.
    /// </summary>
    [Fact]
    public void BothRejectionLogs_NameTheNetwork_AndTheLayer()
    {
        // The API refuses through one writer, which its OnRejected names (OI-326 B1).
        ApiProgram().Should().Contain("options.OnRejected = RateLimitRefusal.OnRejected;");
        var api = ReadSource("Auth_API", "Common", "RateLimiting", "RateLimitRefusal.cs");
        api.Should().Contain("RateLimitAddress.Parse(context.ResolveClientAddress().Address),");
        api.Should().Contain("RateLimitWideLayer.Refused(context.Lease)");

        var gateway = GatewayProgram();
        gateway.Should().Contain("ClientId(context.HttpContext),");
        gateway.Should().Contain("RateLimitWideLayer.Refused(context.Lease)");

        // Both hand the address over, and the one method they refuse through writes its network.
        ReadSource("Auth.Shared", "RateLimiting", "RateLimitRejection.cs").Should().Contain("                client.Network,");
    }

    #endregion

    #region T-A7: no window or queue moved

    [Fact]
    public void NoQueueChanged()
    {
        var gateway = GatewayProgram();
        // The global bucket and the auth, token, api and admin policies are built by GatewayPartitions (review of #231, R2-7).
        Gateway.GatewayLimiterSource.Builder("Api").Should().Contain("QueueLimit = 10");
        foreach (var builder in new[] { "Auth", "Token", "Admin" })
        {
            Regex.Matches(Gateway.GatewayLimiterSource.Builder(builder), @"QueueLimit = (?<value>\w+)").Select(match => match.Groups["value"].Value)
                .Should().NotBeEmpty().And.OnlyContain(value => value == "0", "the {0} policy queues nothing", builder);
        }

        foreach (var policy in new[] { "register", "registration-followup", "app-read", "passkey-lookup" })
        {
            Regex.Matches(PolicyBody(gateway, policy), @"QueueLimit = (?<value>\w+)").Select(match => match.Groups["value"].Value)
                .Should().NotBeEmpty().And.OnlyContain(value => value == "0", "the {0} policy queues nothing", policy);
        }

        Gateway.GatewayLimiterSource.Builder("Global").Should().Contain("QueueLimit = limits.GlobalQueueLimit")
            .And.Contain("QueueProcessingOrder = QueueProcessingOrder.OldestFirst");

        foreach (var policy in CallerPolicyNames)
        {
            PolicyBody(ApiProgram(), policy).Should().Contain("QueueLimit = 0");
        }
        new FixedWindowBudget(20, 60).Options().QueueLimit.Should().Be(0, "a budget's options refuse at once");
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Every bucket built in <paramref name="body"/>: its scope; whether its prefix carries the
    /// barrier's partition for a request counted apart (<c>BrowserRequestBarrier.PartitionPrefix</c>,
    /// OI-326 B3), the same subject in a partition of its own; and whether it counts the caller the
    /// gateway marked (OI-326 PR C: a verified person, else the network) rather than the network alone.
    /// </summary>
    /// <remarks>
    /// Read in Program.cs, where a bucket counts <c>ClientId(context)</c> under the settings version it reads, and in
    /// GatewayPartitions, where the builder is given both (<c>client</c>, <c>settingsVersion</c>) and takes the
    /// <c>Prefix</c> helper; there the token policy's plain bucket counts a <c>subject</c> chosen beside it.
    /// </remarks>
    private static List<(string Scope, bool Apart, bool CountsCaller)> Buckets(string body) =>
        Regex.Matches(body, @"(?:RateLimitSubject\.Address\((?:ClientId\(context\)|client)\)|(?<caller>(?:GatewayCaller\.Of\(context\)|caller)\.Subject\((?:ClientId\(context\)|client)\)|\bsubject))\.FixedWindow\(\s*(?:(?<helper>Prefix\(settingsVersion, context\))|(?<apart>BrowserRequestBarrier\.PartitionPrefix\()?\$""v\{(?:SettingsVersion\(context\)|settingsVersion)\}:(assertion:)?""(?(apart), context\))),\s*wide,\s*""(?<scope>[^""]+)"",")
            .Select(match => (match.Groups["scope"].Value, match.Groups["apart"].Success || match.Groups["helper"].Success, match.Groups["caller"].Success))
            .ToList();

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

    /// <summary>The API's own source files, generated ones left out.</summary>
    private static IEnumerable<string> ApiSources()
    {
        var separator = Path.DirectorySeparatorChar;
        return Directory.GetFiles(Path.Combine(SolutionDirectory(), "Auth_API"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{separator}obj{separator}", StringComparison.Ordinal)
                && !file.Contains($"{separator}bin{separator}", StringComparison.Ordinal));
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
