using Auth.Application.Common.Argon2id;
using Auth.Application.Interfaces;
using ErrorOr;
using MediatR;

namespace Auth.Application.Behaviors;

/// <summary>
/// MediatR pipeline behavior that takes one of the server's Argon2id permits for a request marked
/// <see cref="IArgon2idWork"/> before its handler runs, and gives it back when the handler returns or
/// throws (OI-329, owner decision D5 (a)). Chosen by its type constraint: the container builds it for
/// marked requests only, and every other request never meets it.
/// </summary>
/// <remarks>
/// <para>
/// Registered last, after the bot check, so the permit is held for the handler alone: not while the
/// bot check asks its provider, and never inside a transaction, since the handler opens its own.
/// </para>
/// <para>
/// A request refused at the gate (its queue full, or its second of waiting over) never reaches its
/// handler, so nothing of it is spent: no failed attempt, no counted factor, no link or code used. The
/// refusal is recorded for the API (<see cref="ICapacityRefusal"/>), which answers with its rate
/// limiter's own 429, and its error is returned in place of a result. The caller's own cancellation is
/// thrown, as everywhere else, never answered as a refusal. When it comes while the request waits for a
/// permit, the API is told first that nothing of the request was checked, as for a refusal.
/// </para>
/// </remarks>
public sealed class Argon2idGateBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IArgon2idWork
    where TResponse : IErrorOr
{
    /// <summary>What the refusal's log line names.</summary>
    public const string Limiter = "argon2id";

    private readonly IArgon2idGate _gate;
    private readonly ICapacityRefusal _refusal;

    public Argon2idGateBehavior(IArgon2idGate gate, ICapacityRefusal refusal)
    {
        _gate = gate;
        _refusal = refusal;
    }

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        IDisposable? permit;
        try
        {
            permit = await _gate.TryEnterAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller left while the request waited: its handler never ran.
            _refusal.CallerLeft();
            throw;
        }

        if (permit is null)
        {
            return (dynamic)new List<Error> { _refusal.Refuse(Limiter, _gate.RetryAfter) };
        }

        try
        {
            return await next();
        }
        finally
        {
            permit.Dispose();
        }
    }
}
