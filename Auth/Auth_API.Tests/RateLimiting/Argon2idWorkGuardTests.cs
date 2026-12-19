using System.Reflection;
using Auth.Application.Common.Argon2id;
using Auth.Application.Features.Organizations.AcceptInvitation;
using Auth.Application.Features.Organizations.RegisterWithInvitation;
using Auth.Application.Interfaces;
using Auth.Infrastructure.Authentication;
using Auth_API.Common.RateLimiting;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-329 Q3 and T5: every request whose handler reaches the password hasher carries <see cref="IArgon2idWork"/>,
/// so takes an Argon2id permit before its handler runs, and every request that carries it reaches the hasher; and
/// nothing else in the API reaches the hasher: no controller, middleware, filter, hosted service or notification
/// handler. Read from the code itself: every constructor in the API's assemblies, every implementation of every
/// abstraction they take, down to <see cref="IPasswordHasher"/>; a middleware's <c>Invoke</c> parameters and an
/// action's <c>[FromServices]</c> parameters count as its dependencies.
/// </summary>
/// <remarks>
/// <para>
/// The walk reads constructors, not calls, so it errs on the side of a permit: a request whose handler holds the
/// hasher only through a dependency it uses for something else carries the marker too. Two do today: starting an
/// authenticator's setup (its key factory holds the TOTP service, which hashes recovery codes) and recovering an
/// account with a passkey (the recoverer holds the second-factor verifier, which a passkey never asks).
/// </para>
/// <para>
/// The setup tool (<c>Auth_Setup</c>) hashes outside the API, alone, and is not walked: it builds its own hasher.
/// </para>
/// <para>
/// Deliberate break, verified red: the marker removed from <c>ChangePasswordCommand</c>.
/// </para>
/// </remarks>
public sealed class Argon2idWorkGuardTests
{
    private static readonly Assembly[] ApiAssemblies =
    [
        typeof(IPasswordHasher).Assembly,                         // Auth.Application
        typeof(Argon2PasswordHasher).Assembly,                    // Auth.Infrastructure
        typeof(SignInAttemptContext).Assembly,                    // Auth_API
        typeof(Auth.Shared.RateLimiting.RateLimitSubject).Assembly, // Auth.Shared
        typeof(Auth.Domain.Entities.User).Assembly,               // Auth.Domain
    ];

    private static readonly Lazy<DependencyGraph> Graph = new(() => new DependencyGraph(ApiAssemblies));

    [Fact]
    public void EveryRequestWhoseHandlerReachesTheHasher_CarriesTheMarker_AndEveryMarkedOneReachesIt()
    {
        var graph = Graph.Value;
        var reaching = graph.Handlers
            .Where(handler => graph.ReachesTheHasher(handler.Handler))
            .Select(handler => handler.Request)
            .Distinct()
            .ToList();
        var marked = ApiAssemblies.SelectMany(LoadableTypes)
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IArgon2idWork).IsAssignableFrom(type))
            .ToList();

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
        var markedHandlers = graph.Handlers
            .Where(handler => typeof(IArgon2idWork).IsAssignableFrom(handler.Request))
            .Select(handler => handler.Handler)
            .ToHashSet();

        var entries = graph.Entries.Where(graph.ReachesTheHasher).ToList();

        entries.Should().NotBeEmpty("the handlers themselves are entries, so the walk must find some");
        entries.Should().OnlyContain(entry => markedHandlers.Contains(entry),
            "Argon2id runs only under a request's permit: {0} reach the hasher outside one",
            string.Join(", ", entries.Where(entry => !markedHandlers.Contains(entry)).Select(entry => entry.Name)));
    }

    /// <summary>
    /// A marked request's handler that sends another request would take a second permit while it holds one: under
    /// a flood the inner request would be refused after its outer one had already spent something. The one such
    /// handler today sends a request that is not marked.
    /// </summary>
    [Fact]
    public void NoMarkedRequestsHandler_SendsAnotherMarkedRequest()
    {
        var graph = Graph.Value;
        var senders = graph.Handlers
            .Where(handler => typeof(IArgon2idWork).IsAssignableFrom(handler.Request))
            .Select(handler => handler.Handler)
            .Where(handler => graph.DependenciesOf(handler).Any(type => type == typeof(ISender) || type == typeof(IMediator)))
            .Distinct()
            .ToList();

        senders.Should().Equal(new[] { typeof(RegisterWithInvitationCommandHandler) },
            "a new marked handler that sends a request needs the same look as this one");
        typeof(IArgon2idWork).IsAssignableFrom(typeof(AcceptInvitationCommand)).Should().BeFalse(
            "the invitation's acceptance runs inside the registration's permit, and must not wait for a second");
    }

    /// <summary>T8: the setup tool hashes as it did: its own hasher, no gate, a real Argon2id run.</summary>
    [Fact]
    public void TheSetupTool_HashesAsBefore_WithNoGate()
    {
        var hasher = Argon2PasswordHasher.CreateDefault();

        var hash = hasher.HashPassword("a setup tool's long password");

        hash.Should().StartWith("$argon2id$");
        hasher.VerifyPassword("a setup tool's long password", hash).Should().BeTrue();
        typeof(Argon2PasswordHasher).GetConstructors()
            .SelectMany(constructor => constructor.GetParameters())
            .Should().NotContain(parameter => parameter.ParameterType == typeof(IArgon2idGate),
                "the hasher is unchanged: the gate is the request's, around it");
    }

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

    /// <summary>
    /// What every concrete type of the API's assemblies takes (its constructors' parameters, a middleware's
    /// <c>Invoke</c> parameters after the context, an action's <c>[FromServices]</c> parameters, each collection or
    /// factory unwrapped to what it holds), and which implementations each abstraction has.
    /// </summary>
    private sealed class DependencyGraph
    {
        private readonly HashSet<Type> _known;
        private readonly List<Type> _concrete;
        private readonly Dictionary<Type, HashSet<Type>> _takes = [];
        private readonly HashSet<Type> _reaching;

        public DependencyGraph(IEnumerable<Assembly> assemblies)
        {
            var types = assemblies.SelectMany(LoadableTypes).Where(type => !type.IsGenericTypeDefinition).ToList();
            _known = [.. types, typeof(IPasswordHasher), typeof(ISender), typeof(IMediator)];
            _concrete = types.Where(type => type is { IsClass: true, IsAbstract: false }).ToList();

            foreach (var type in _concrete)
            {
                foreach (var dependency in Parameters(type).Select(parameter => Unwrap(parameter.ParameterType)).Where(_known.Contains))
                {
                    DependenciesOfMutable(type).Add(dependency);
                }
            }

            Handlers = _concrete
                .SelectMany(type => type.GetInterfaces()
                    .Where(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IRequestHandler<,>))
                    .Select(contract => (Handler: type, Request: contract.GetGenericArguments()[0])))
                .ToList();

            // A concrete type nothing takes, directly or through an abstraction it implements, is where work enters:
            // a handler, a controller, a middleware, a hosted service, a notification handler.
            var taken = _takes.Values.SelectMany(dependencies => dependencies).ToHashSet();
            Entries = _concrete
                .Where(type => !taken.Contains(type) && !taken.Any(dependency => dependency != type && dependency.IsAssignableFrom(type)))
                .ToList();

            _reaching = Reaching();
        }

        public IReadOnlyList<(Type Handler, Type Request)> Handlers { get; }

        public IReadOnlyList<Type> Entries { get; }

        public bool ReachesTheHasher(Type type) => _reaching.Contains(type);

        public IReadOnlyCollection<Type> DependenciesOf(Type type) =>
            _takes.TryGetValue(type, out var dependencies) ? dependencies : [];

        private HashSet<Type> DependenciesOfMutable(Type type) =>
            _takes.TryGetValue(type, out var dependencies) ? dependencies : _takes[type] = [];

        /// <summary>Every type from which the hasher can be reached: back from it, through takers and implementations.</summary>
        private HashSet<Type> Reaching()
        {
            var reaching = new HashSet<Type> { typeof(IPasswordHasher) };
            var next = new Queue<Type>(reaching);
            while (next.TryDequeue(out var reached))
            {
                // Whoever takes it, and every abstraction it implements, which its takers reach it through.
                var takers = _takes.Where(pair => pair.Value.Contains(reached)).Select(pair => pair.Key);
                var abstractions = reached is { IsClass: true, IsAbstract: false }
                    ? _known.Where(type => (type.IsInterface || type.IsAbstract) && type != reached && type.IsAssignableFrom(reached))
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
}
