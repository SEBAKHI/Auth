using System.Reflection;
using System.Text.RegularExpressions;
using Auth.Application.Common.Argon2id;
using Auth.Application.Features.Organizations.AcceptInvitation;
using Auth.Application.Features.Organizations.RegisterWithInvitation;
using Auth.Application.Interfaces;
using Auth.Application.Security;
using Auth.Infrastructure.Authentication;
using Auth_API.Common.RateLimiting;
using ErrorOr;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-329 Q3 and T5: what reaches the password hasher, read from the code itself. Every request whose handler reaches
/// it carries <see cref="IArgon2idWork"/>, so takes an Argon2id permit before its handler runs, and every marked request
/// reaches it; nothing else in the API reaches it. And F1: every request whose handler reaches the breach corpus
/// carries <see cref="ICandidatePasswordRequest"/>, so asks it before the permit.
/// </summary>
/// <remarks>
/// <para>
/// What the walk proves: over every type of the API's assemblies, open generic ones included, each constructor's
/// parameters, a middleware's <c>Invoke</c> parameters and an action's <c>[FromServices]</c> parameters are its
/// dependencies, each collection or factory unwrapped, and an abstraction depends on each of its implementations,
/// an open generic one included. A type reaches the hasher when a chain of those dependencies ends at
/// <see cref="IPasswordHasher"/> or at one of its implementations.
/// </para>
/// <para>
/// What it does not prove, and the source scans below cover: a lookup through the service provider, a hasher built
/// with <c>new</c>, a marked request built outside an MVC action, and what a handler sends through MediatR. And it
/// reads constructors, not calls, so it errs on the side of a permit: two requests today hold the hasher only
/// through a dependency they use for something else (deviation row 493).
/// </para>
/// <para>
/// The setup tool (<c>Auth_Setup</c>) hashes outside the API, alone, and is not walked: it builds its own hasher.
/// </para>
/// <para>
/// Deliberate break, verified red: the marker removed from <c>ChangePasswordCommand</c>. And each blind spot the walk
/// closed has a probe below that goes red when the walk loses it.
/// </para>
/// </remarks>
public sealed class Argon2idWorkGuardTests
{
    private static readonly Assembly[] ApiAssemblies =
    [
        typeof(IPasswordHasher).Assembly,                           // Auth.Application
        typeof(Argon2PasswordHasher).Assembly,                      // Auth.Infrastructure
        typeof(SignInAttemptContext).Assembly,                      // Auth_API
        typeof(Auth.Shared.RateLimiting.RateLimitSubject).Assembly, // Auth.Shared
        typeof(Auth.Domain.Entities.User).Assembly,                 // Auth.Domain
    ];

    private static readonly Lazy<DependencyGraph> Graph = new(() => new DependencyGraph(ApiAssemblies.SelectMany(LoadableTypes)));

    private static readonly Lazy<SourceTree> Sources = new(() => new SourceTree(SolutionDirectory()));

    #region The walk

    [Fact]
    public void EveryRequestWhoseHandlerReachesTheHasher_CarriesTheMarker_AndEveryMarkedOneReachesIt()
    {
        var graph = Graph.Value;
        var reaching = graph.RequestsReaching(typeof(IPasswordHasher));
        var marked = Marked(typeof(IArgon2idWork));

        reaching.Should().Contain(typeof(Auth.Application.Features.Authentication.Login.LoginCommand),
            "the walk must find the password sign-in, or it proves nothing");
        reaching.Should().Contain(typeof(Auth.Application.Features.ApiKeys.ValidateApiKey.ValidateApiKeyQuery),
            "the walk must find the API key check, which reaches the hasher through no shared helper");
        marked.Should().BeEquivalentTo(reaching,
            "a request whose handler reaches the hasher takes a permit before it runs, and only such a request does: "
            + "missing marks: {0}; marks too many: {1}",
            string.Join(", ", reaching.Except(marked).Select(type => type.Name)),
            string.Join(", ", marked.Except(reaching).Select(type => type.Name)));
    }

    [Fact]
    public void NothingButTheHandlerOfAMarkedRequest_ReachesTheHasher()
    {
        var graph = Graph.Value;
        var entries = graph.EntriesReaching(typeof(IPasswordHasher));

        entries.Should().NotBeEmpty("the handlers themselves are entries, so the walk must find some");
        entries.Should().OnlyContain(entry => MarkedHandlers(graph, typeof(IArgon2idWork)).Contains(entry),
            "Argon2id runs only under a request's permit: {0} reach the hasher outside one",
            string.Join(", ", entries.Where(entry => !MarkedHandlers(graph, typeof(IArgon2idWork)).Contains(entry)).Select(entry => entry.Name)));
    }

    /// <summary>
    /// F4: the behavior's own constraint asks for an ErrorOr response. A marked request that returned anything else
    /// would quietly get no behavior, so no permit.
    /// </summary>
    [Fact]
    public void EveryMarkedRequest_ReturnsAnErrorOr_SoTheBehaviorIsBuiltForIt()
    {
        var marked = Marked(typeof(IArgon2idWork)).Concat(Marked(typeof(ICandidatePasswordRequest))).Distinct().ToList();

        marked.Should().NotBeEmpty();
        marked.Where(type => !ReturnsAnErrorOr(type)).Should().BeEmpty();
    }

    /// <summary>F1: every request whose handler reaches the breach corpus asks it before the permit, and only those.</summary>
    /// <remarks>Deliberate break, verified red: the marker taken off <c>ResetPasswordCommand</c>.</remarks>
    [Fact]
    public void EveryRequestWhoseHandlerReachesTheBreachCorpus_AsksItBeforeThePermit()
    {
        var graph = Graph.Value;
        var reaching = graph.RequestsReaching(typeof(IBreachedPasswordChecker));
        var marked = Marked(typeof(ICandidatePasswordRequest));

        reaching.Should().HaveCount(7, "the six password-setting requests, the change a held sign-in sends among them, and the manual entry's hashing request, which carries one per person, are the breach evaluator's callers");
        marked.Should().BeEquivalentTo(reaching);
    }

    /// <summary>
    /// A marked request's handler that sent another marked request would take a second permit while it holds one:
    /// under a flood the inner request would be refused after its outer one had already spent something. Read through
    /// everything a marked handler reaches, and through what each sent request's own handler sends in turn.
    /// </summary>
    [Fact]
    public void NoMarkedRequestsHandler_SendsAMarkedRequest_HoweverFarDown()
    {
        var graph = Graph.Value;
        var sources = Sources.Value;

        // And every notification handler, which may run inside any marked request's permit when it publishes an event.
        var sent = graph.SentFrom(MarkedHandlers(graph, typeof(IArgon2idWork)).Concat(graph.NotificationHandlers), sources.SentRequests).ToList();

        sent.Should().Contain(typeof(AcceptInvitationCommand), "the walk must find the one send there is, or it proves nothing");
        sent.Where(type => typeof(IArgon2idWork).IsAssignableFrom(type)).Should().BeEmpty(
            "a request sent inside a permit must not wait for a second one");
        graph.Senders(MarkedHandlers(graph, typeof(IArgon2idWork))).Should().BeEquivalentTo(
            new[] { typeof(RegisterWithInvitationCommandHandler) },
            "a new marked handler that sends a request needs the same look as these");
    }

    #endregion

    #region The source scans

    /// <summary>F4: the hasher is built in two places only: Program.cs's one instance and the setup tool's own.</summary>
    [Fact]
    public void TheHasher_IsBuiltOnlyWhereTheApiRegistersIt_AndInTheSetupTool()
    {
        var builds = Sources.Value.Matches(SourceTree.HasherBuilt).ToList();

        builds.Should().NotBeEmpty("the scan must find Program.cs's instance, or it proves nothing");
        builds.Select(match => match.File).Distinct().Should().BeEquivalentTo(
            new[] { "Auth/Auth_API/Program.cs", "Auth/Auth_Setup/SeededAdministratorPassword.cs" },
            "anywhere else, a hasher would run Argon2id with no permit");
    }

    /// <summary>
    /// F4: no code looks up a service that reaches the hasher through the service provider, which the walk cannot see,
    /// except Program.cs's registrations, which build the services the walk reads.
    /// </summary>
    [Fact]
    public void NoServiceThatReachesTheHasher_IsLookedUpOutsideProgramCs()
    {
        var reachingNames = Graph.Value.NamesReaching(typeof(IPasswordHasher));

        var lookups = Sources.Value.Lookups().Where(lookup => reachingNames.Contains(lookup.TypeName)).ToList();

        lookups.Should().NotBeEmpty("Program.cs looks up the hasher for the TOTP service, so the scan must find that");
        lookups.Where(lookup => lookup.File != "Auth/Auth_API/Program.cs").Should().BeEmpty();
    }

    /// <summary>
    /// F4: a marked request is built only in an MVC action, so its refusal always reaches the result filter. Two
    /// exceptions, whose handlers hold no permit, have written nothing when they ask, and return the refusal as their
    /// own. The manual entry of several people hashes their passwords in a request of its own, so no permit is held
    /// while it saves them (OI-341, <c>TheManualEntry_HoldsNoPermitWhileItSaves_AndABusyServerAddsNobody</c>). The
    /// sign-in with a new password makes the change in one, so none is held while it waits for the next second
    /// (OI-318, <c>OnlyTheChangeTakesAPermit_NeverTheWait_AndABusyServerLeavesTheTicketGood</c>).
    /// </summary>
    [Fact]
    public void EveryMarkedRequest_IsBuiltOnlyInAController()
    {
        var sources = Sources.Value;
        var controllerFiles = sources.FilesDeclaring(ControllerNames()).ToHashSet();

        var built = sources.Constructions(Marked(typeof(IArgon2idWork)).Select(type => type.Name)).ToList();

        built.Should().Contain(site => site.TypeName == "LoginCommand", "the scan must find the sign-in, or it proves nothing");
        built.Where(site => !controllerFiles.Contains(site.File)).Select(site => (site.TypeName, Path.GetFileName(site.File))).Should().BeEquivalentTo(
            [
                ("HashNewAccountPasswordsCommand", "CreateUsersCommandHandler.cs"),
                ("ReplaceOwedPasswordCommand", "SignInWithNewPasswordCommandHandler.cs"),
            ],
            "built anywhere else, a refusal would reach a caller that reads the placeholder as an answer");
    }

    /// <summary>
    /// F6: every action that sends a marked request can answer the gate's 429, so its OpenAPI description says so.
    /// Read from each action's own code: the requests it builds, through its async state machine, or binds.
    /// </summary>
    /// <remarks>Deliberate break, verified red: the 429 taken off the password change.</remarks>
    [Fact]
    public void EveryActionThatSendsAMarkedRequest_DeclaresThe429()
    {
        var marked = Marked(typeof(IArgon2idWork)).ToHashSet();
        var actions = typeof(SignInAttemptContext).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(ControllerBase).IsAssignableFrom(type))
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(action => RequestsOf(action).Any(marked.Contains))
            .ToList();

        actions.Should().Contain(action => action.Name == "ChangePassword", "the scan must find the password change, or it proves nothing");
        actions.Where(action => !action.GetCustomAttributes<ProducesResponseTypeAttribute>().Any(declared => declared.StatusCode == 429))
            .Select(action => action.DeclaringType!.Name + "." + action.Name)
            .Should().BeEmpty();
    }

    /// <summary>The request types an action builds (a newobj in its body, or in its async state machine's) or binds.</summary>
    private static IEnumerable<Type> RequestsOf(MethodInfo action)
    {
        var body = (MethodBase?)action.GetCustomAttribute<System.Runtime.CompilerServices.AsyncStateMachineAttribute>()?.StateMachineType
            .GetMethod("MoveNext", BindingFlags.NonPublic | BindingFlags.Instance) ?? action;
        var il = body.GetMethodBody()?.GetILAsByteArray() ?? [];
        for (var i = 0; i + 4 < il.Length; i++)
        {
            if (il[i] != 0x73)
            {
                continue;
            }

            MethodBase? constructor = null;
            try
            {
                constructor = body.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1));
            }
            catch (Exception exception) when (exception is ArgumentException or BadImageFormatException)
            {
                // A 0x73 byte inside another instruction's operand.
            }

            if (constructor is ConstructorInfo { DeclaringType: { } built })
            {
                yield return built;
            }
        }

        foreach (var parameter in action.GetParameters())
        {
            yield return parameter.ParameterType;
        }
    }

    #endregion

    #region Probes: each blind spot the walk closed goes red here when the walk loses it

    [Fact]
    public void Probe_AHandlerThatTakesTheHashersImplementation_ReachesIt()
    {
        var graph = new DependencyGraph(ApiAssemblies.SelectMany(LoadableTypes).Append(typeof(TakesTheImplementation)));

        graph.RequestsReaching(typeof(IPasswordHasher)).Should().Contain(typeof(ProbeRequest),
            "a handler that takes Argon2PasswordHasher itself reaches Argon2id as surely as one that takes the interface");
    }

    [Fact]
    public void Probe_AnOpenGenericBehaviorThatTakesTheHasher_IsAnEntryThatReachesIt()
    {
        var graph = new DependencyGraph(ApiAssemblies.SelectMany(LoadableTypes).Append(typeof(HashingBehavior<,>)));

        graph.EntriesReaching(typeof(IPasswordHasher)).Should().Contain(typeof(HashingBehavior<,>),
            "a behavior runs for every request, so one that hashes would hash outside any permit");
    }

    [Fact]
    public void Probe_AMarkedRequestWithoutAnErrorOr_IsFound()
    {
        ReturnsAnErrorOr(typeof(MarkedWithoutErrorOr)).Should().BeFalse();
        ReturnsAnErrorOr(typeof(ProbeRequest)).Should().BeTrue();
    }

    [Fact]
    public void Probe_TheSourceScans_FindAHasherBuilt_AServiceLookedUp_AndARequestBuilt_OutsideTheirPlaces()
    {
        var probe = SourceTree.Of(new Dictionary<string, string>
        {
            ["Auth/Auth.Application/Probe.cs"] =
                "var hasher = Argon2PasswordHasher.CreateDefault(); var other = new Argon2PasswordHasher(options);\n"
                + "var totp = provider.GetRequiredService<ITotpService>(); var keys = provider.GetService(typeof(IApiKeyGenerator));\n"
                + "await sender.Send(new LoginCommand(email, password, ip, agent));",
        });

        probe.Matches(SourceTree.HasherBuilt).Should().HaveCount(2);
        probe.Lookups().Select(lookup => lookup.TypeName).Should().BeEquivalentTo(new[] { "ITotpService", "IApiKeyGenerator" });
        probe.Constructions(["LoginCommand"]).Should().ContainSingle().Which.File.Should().Be("Auth/Auth.Application/Probe.cs");
        probe.SentRequests("Auth/Auth.Application/Probe.cs").Should().Equal("LoginCommand");
    }

    [Fact]
    public void Probe_AMarkedRequestSentTwoLevelsDown_IsFound()
    {
        var graph = new DependencyGraph(ApiAssemblies.SelectMany(LoadableTypes)
            .Concat([typeof(OuterHandler), typeof(SendingHelper), typeof(InnerHandler)]));
        IEnumerable<string> Sends(Type type) => type == typeof(SendingHelper) ? ["ProbeInnerRequest"]
            : type == typeof(InnerHandler) ? ["LoginCommand"] : [];

        graph.SentFrom([typeof(OuterHandler)], file => [], Sends).Should().Contain(
            typeof(Auth.Application.Features.Authentication.Login.LoginCommand),
            "the outer handler's helper sends a request whose own handler sends a marked one");
    }

    public sealed record ProbeRequest : IRequest<ErrorOr<Success>>;

    public sealed record ProbeInnerRequest : IRequest<ErrorOr<Success>>;

    public sealed record MarkedWithoutErrorOr : IRequest<string>, IArgon2idWork;

    public sealed class TakesTheImplementation(Argon2PasswordHasher hasher) : IRequestHandler<ProbeRequest, ErrorOr<Success>>
    {
        public Task<ErrorOr<Success>> Handle(ProbeRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<ErrorOr<Success>>(hasher.NeedsRehash(string.Empty) ? Result.Success : Result.Success);
    }

    public sealed class HashingBehavior<TRequest, TResponse>(IPasswordHasher hasher) : IPipelineBehavior<TRequest, TResponse>
        where TRequest : notnull
    {
        public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken) =>
            hasher.NeedsRehash(string.Empty) ? next() : next();
    }

    public sealed class SendingHelper(ISender sender)
    {
        public ISender Sender { get; } = sender;
    }

    public sealed class OuterHandler(SendingHelper helper) : IRequestHandler<ProbeRequest, ErrorOr<Success>>
    {
        public Task<ErrorOr<Success>> Handle(ProbeRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<ErrorOr<Success>>(helper.Sender is null ? Result.Success : Result.Success);
    }

    public sealed class InnerHandler(ISender sender) : IRequestHandler<ProbeInnerRequest, ErrorOr<Success>>
    {
        public Task<ErrorOr<Success>> Handle(ProbeInnerRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<ErrorOr<Success>>(sender is null ? Result.Success : Result.Success);
    }

    #endregion

    /// <summary>T8: the setup tool hashes as before, through its own path: its own hasher, a real Argon2id run, no gate.</summary>
    [Fact]
    public void TheSetupTool_HashesAsBefore_WithNoGate()
    {
        var hash = Auth_Setup.SeededAdministratorPassword.Hash("a setup tool's long password");

        hash.Should().StartWith("$argon2id$");
        Argon2PasswordHasher.CreateDefault().VerifyPassword("a setup tool's long password", hash!).Should().BeTrue();
        typeof(Argon2PasswordHasher).GetConstructors()
            .SelectMany(constructor => constructor.GetParameters())
            .Should().NotContain(parameter => parameter.ParameterType == typeof(IArgon2idGate),
                "the hasher is unchanged: the gate is the request's, around it");
    }

    private static List<Type> Marked(Type marker) =>
        ApiAssemblies.SelectMany(LoadableTypes)
            .Where(type => type is { IsClass: true, IsAbstract: false } && marker.IsAssignableFrom(type))
            .ToList();

    private static HashSet<Type> MarkedHandlers(DependencyGraph graph, Type marker) =>
        graph.Handlers.Where(handler => marker.IsAssignableFrom(handler.Request)).Select(handler => handler.Handler).ToHashSet();

    private static bool ReturnsAnErrorOr(Type request) =>
        request.GetInterfaces()
            .Where(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IRequest<>))
            .Select(contract => contract.GetGenericArguments()[0])
            .Any(response => typeof(IErrorOr).IsAssignableFrom(response));

    private static IEnumerable<string> ControllerNames() =>
        typeof(SignInAttemptContext).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(ControllerBase).IsAssignableFrom(type))
            .Select(type => type.Name);

    private static IEnumerable<Type> LoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.OfType<Type>();
        }
    }

    private static string SolutionDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Auth.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Auth.sln not found above the test output directory.");
    }

    /// <summary>
    /// What every concrete type takes (its constructors' parameters, a middleware's <c>Invoke</c> parameters after the
    /// context, an action's <c>[FromServices]</c> parameters, each collection or factory unwrapped), and which
    /// implementations each abstraction has, an open generic implementation of a closed generic abstraction included.
    /// </summary>
    private sealed class DependencyGraph
    {
        private readonly HashSet<Type> _known;
        private readonly List<Type> _concrete;
        private readonly Dictionary<Type, HashSet<Type>> _takes = [];

        public DependencyGraph(IEnumerable<Type> types)
        {
            var all = types.Distinct().ToList();
            _known = [.. all, typeof(IPasswordHasher), typeof(IBreachedPasswordChecker), typeof(ISender), typeof(IMediator)];
            _concrete = all.Where(type => type is { IsClass: true, IsAbstract: false }).ToList();

            foreach (var type in _concrete)
            {
                foreach (var dependency in Parameters(type).Select(parameter => Unwrap(parameter.ParameterType)).Select(Known).OfType<Type>())
                {
                    DependenciesOfMutable(type).Add(dependency);
                }
            }

            Handlers = _concrete
                .SelectMany(type => type.GetInterfaces()
                    .Where(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IRequestHandler<,>))
                    .Select(contract => (Handler: type, Request: contract.GetGenericArguments()[0])))
                .ToList();

            // A concrete type nothing takes, directly or through an abstraction it implements, is where work enters: a
            // handler, a controller, a middleware, a hosted service, a notification handler, a pipeline behavior.
            var taken = _takes.Values.SelectMany(dependencies => dependencies).ToHashSet();
            Entries = _concrete.Where(type => !taken.Contains(type) && !taken.Any(dependency => dependency != type && Implements(type, dependency))).ToList();
        }

        public IReadOnlyList<(Type Handler, Type Request)> Handlers { get; }

        public IReadOnlyList<Type> Entries { get; }

        public IEnumerable<Type> NotificationHandlers => _concrete.Where(type => type.GetInterfaces()
            .Any(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(INotificationHandler<>)));

        public List<Type> RequestsReaching(Type target)
        {
            var reaching = Reaching(target);
            return Handlers.Where(handler => reaching.Contains(handler.Handler)).Select(handler => handler.Request).Distinct().ToList();
        }

        public List<Type> EntriesReaching(Type target)
        {
            var reaching = Reaching(target);
            return Entries.Where(reaching.Contains).ToList();
        }

        public HashSet<string> NamesReaching(Type target) => Reaching(target).Select(SourceTree.NameOf).ToHashSet();

        /// <summary>The types among <paramref name="handlers"/>' reach that hold a sender: who may send a request.</summary>
        public List<Type> Senders(IEnumerable<Type> handlers) =>
            handlers.Where(handler => Closure(handler).Any(type => DependenciesOf(type).Any(IsSender))).Distinct().ToList();

        /// <summary>
        /// Every request sent, however far down, from <paramref name="handlers"/>: by any type their closure reaches that
        /// holds a sender, and then by the handlers of what those send, in turn.
        /// </summary>
        public IEnumerable<Type> SentFrom(IEnumerable<Type> handlers, Func<string, IEnumerable<string>> sentInFile) =>
            SentFrom(handlers, file => sentInFile(file), type => []);

        public IEnumerable<Type> SentFrom(
            IEnumerable<Type> handlers, Func<string, IEnumerable<string>> sentInFile, Func<Type, IEnumerable<string>> sentByType)
        {
            var requestsByName = Handlers.Select(handler => handler.Request).Distinct().GroupBy(request => request.Name)
                .ToDictionary(group => group.Key, group => group.First());
            var seen = new HashSet<Type>();
            var next = new Queue<Type>(handlers);
            var sent = new HashSet<Type>();
            while (next.TryDequeue(out var handler))
            {
                if (!seen.Add(handler))
                {
                    continue;
                }

                foreach (var sender in Closure(handler).Where(type => DependenciesOf(type).Any(IsSender)))
                {
                    var names = sentByType(sender).Concat(SentInFilesOf(sender, sentInFile));
                    foreach (var request in names.Select(name => requestsByName.GetValueOrDefault(name)).OfType<Type>())
                    {
                        if (sent.Add(request))
                        {
                            foreach (var inner in Handlers.Where(h => h.Request == request))
                            {
                                next.Enqueue(inner.Handler);
                            }
                        }
                    }
                }
            }

            return sent;
        }

        private static IEnumerable<string> SentInFilesOf(Type type, Func<string, IEnumerable<string>> sentInFile) =>
            Sources.Value.FilesDeclaring([SourceTree.NameOf(type)]).SelectMany(sentInFile);

        private static bool IsSender(Type type) => type == typeof(ISender) || type == typeof(IMediator);

        private IReadOnlyCollection<Type> DependenciesOf(Type type) =>
            _takes.TryGetValue(type, out var dependencies) ? dependencies : [];

        private HashSet<Type> DependenciesOfMutable(Type type) =>
            _takes.TryGetValue(type, out var dependencies) ? dependencies : _takes[type] = [];

        /// <summary>The type and everything it takes, transitively, through implementations.</summary>
        private HashSet<Type> Closure(Type start)
        {
            var closure = new HashSet<Type>();
            var next = new Queue<Type>([start]);
            while (next.TryDequeue(out var type))
            {
                if (!closure.Add(type))
                {
                    continue;
                }

                foreach (var dependency in DependenciesOf(type))
                {
                    next.Enqueue(dependency);
                    foreach (var implementation in _concrete.Where(candidate => candidate != dependency && Implements(candidate, dependency)))
                    {
                        next.Enqueue(implementation);
                    }
                }
            }

            return closure;
        }

        /// <summary>Every type from which <paramref name="target"/> or one of its implementations can be reached.</summary>
        private HashSet<Type> Reaching(Type target)
        {
            var reaching = new HashSet<Type> { target };
            foreach (var implementation in _concrete.Where(type => Implements(type, target)))
            {
                reaching.Add(implementation);
            }

            var next = new Queue<Type>(reaching);
            while (next.TryDequeue(out var reached))
            {
                // Whoever takes it, and every abstraction it implements, which its takers reach it through.
                var takers = _takes.Where(pair => pair.Value.Contains(reached)).Select(pair => pair.Key);
                var abstractions = reached is { IsClass: true, IsAbstract: false }
                    ? _known.Where(type => (type.IsInterface || type.IsAbstract) && type != reached && Implements(reached, type))
                    : [];

                foreach (var type in takers.Concat(abstractions))
                {
                    if (reaching.Add(type))
                    {
                        next.Enqueue(type);
                    }
                }
            }

            return reaching;
        }

        /// <summary>
        /// Whether <paramref name="implementation"/> implements <paramref name="abstraction"/>: assignable, or an open
        /// generic type whose definition implements the abstraction's definition.
        /// </summary>
        private static bool Implements(Type implementation, Type abstraction)
        {
            if (abstraction.IsAssignableFrom(implementation))
            {
                return true;
            }

            if (!implementation.IsGenericTypeDefinition || !abstraction.IsGenericType)
            {
                return false;
            }

            var definition = abstraction.GetGenericTypeDefinition();
            return implementation.GetInterfaces().Any(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == definition);
        }

        /// <summary>The known type a parameter names: itself, or, for a closed generic of a known open one, that one.</summary>
        private Type? Known(Type type)
        {
            if (_known.Contains(type))
            {
                return type;
            }

            return type.IsGenericType && _known.Contains(type.GetGenericTypeDefinition()) ? type.GetGenericTypeDefinition() : null;
        }

        private static IEnumerable<ParameterInfo> Parameters(Type type)
        {
            const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            var constructors = type.GetConstructors(Instance).SelectMany(constructor => constructor.GetParameters());
            var invoke = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(method => method.Name is "Invoke" or "InvokeAsync"
                    && method.GetParameters().FirstOrDefault()?.ParameterType == typeof(HttpContext))
                .SelectMany(method => method.GetParameters().Skip(1));
            var fromServices = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .SelectMany(method => method.GetParameters())
                .Where(parameter => parameter.GetCustomAttribute<FromServicesAttribute>() is not null);

            return constructors.Concat(invoke).Concat(fromServices);
        }

        private static Type Unwrap(Type type)
        {
            while (type.IsGenericType && type.GetGenericTypeDefinition() is var definition
                && (definition == typeof(IEnumerable<>) || definition == typeof(IReadOnlyList<>)
                    || definition == typeof(IReadOnlyCollection<>) || definition == typeof(IList<>)
                    || definition == typeof(Lazy<>) || definition == typeof(Func<>)))
            {
                type = type.GetGenericArguments()[0];
            }

            return type;
        }
    }

    /// <summary>The API's C# sources under <c>Auth/</c>, tests, build output and the setup tool's tests left out.</summary>
    private sealed class SourceTree
    {
        /// <summary>A hasher built rather than resolved.</summary>
        public static readonly Regex HasherBuilt = new(@"new\s+Argon2PasswordHasher\s*\(|Argon2PasswordHasher\s*\.\s*CreateDefault\s*\(");

        private static readonly Regex Lookup = new(
            @"Get(?:Required)?Services?\s*<\s*(?<type>\w+)\s*>|GetService\s*\(\s*typeof\s*\(\s*(?<type>\w+)\s*\)");

        private static readonly Regex Sent = new(@"\.Send\(\s*new\s+(?<type>\w+)");

        private readonly IReadOnlyDictionary<string, string> _files;

        private SourceTree(IReadOnlyDictionary<string, string> files) => _files = files;

        public SourceTree(string authDirectory)
            : this(Directory.EnumerateFiles(authDirectory, "*.cs", SearchOption.AllDirectories)
                .Where(path => !Regex.IsMatch(path, @"[\\/](bin|obj|Auth_API\.Tests)[\\/]"))
                .ToDictionary(
                    path => "Auth/" + Path.GetRelativePath(authDirectory, path).Replace('\\', '/'),
                    File.ReadAllText))
        {
        }

        public static SourceTree Of(IReadOnlyDictionary<string, string> files) => new(files);

        public static string NameOf(Type type) => type.Name.Split('`')[0];

        public IEnumerable<(string File, string Text)> Matches(Regex pattern) =>
            _files.SelectMany(file => pattern.Matches(file.Value).Select(match => (file.Key, match.Value)));

        public IEnumerable<(string File, string TypeName)> Lookups() =>
            _files.SelectMany(file => Lookup.Matches(file.Value).Select(match => (file.Key, match.Groups["type"].Value)));

        public IEnumerable<(string File, string TypeName)> Constructions(IEnumerable<string> typeNames)
        {
            var pattern = new Regex(@"new\s+(?<type>" + string.Join("|", typeNames.Select(Regex.Escape)) + @")\s*[({]");
            return _files.SelectMany(file => pattern.Matches(file.Value).Select(match => (file.Key, match.Groups["type"].Value)));
        }

        public IEnumerable<string> FilesDeclaring(IEnumerable<string> typeNames)
        {
            var pattern = new Regex(@"\b(?:class|record)\s+(?:" + string.Join("|", typeNames.Select(Regex.Escape)) + @")\b");
            return _files.Where(file => pattern.IsMatch(file.Value)).Select(file => file.Key);
        }

        public IEnumerable<string> SentRequests(string file) =>
            _files.TryGetValue(file, out var text) ? Sent.Matches(text).Select(match => match.Groups["type"].Value) : [];
    }
}
