using Auth.Application.Interfaces;
using Auth.Application.Security;
using ErrorOr;
using MediatR;

namespace Auth.Application.Behaviors;

/// <summary>
/// MediatR pipeline behavior that asks the breach corpus about a request's candidate password before the request
/// takes an Argon2id permit (OI-329, F1). Registered after the bot check and before the gate, and chosen by its type
/// constraint: only the requests marked <see cref="ICandidatePasswordRequest"/> meet it.
/// </summary>
/// <remarks>
/// <para>
/// The range service is an outside call, and an Argon2id permit held while it answers is a permit no Argon2id uses:
/// a caller who repeats a request that ends at the breach check (a right code and a breached password, which nothing
/// charges) would otherwise fill the gate with waits on another server.
/// </para>
/// <para>
/// It decides nothing. The answer is kept for the request (<see cref="IPasswordBreachEvaluator.PrefetchAsync"/>), and
/// the handler's own evaluation, at its usual place, reads it without a second call: the errors people see come in
/// the same order, and a breached password accepted with a warning is warned about once, by the request that sets
/// it. What it costs: a request that fails before the check (a wrong code, link or current password, a password
/// too weak) now asks the range service too.
/// </para>
/// </remarks>
public sealed class PasswordBreachCheckBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : ICandidatePasswordRequest
    where TResponse : IErrorOr
{
    private readonly IPasswordBreachEvaluator _evaluator;

    public PasswordBreachCheckBehavior(IPasswordBreachEvaluator evaluator)
    {
        _evaluator = evaluator;
    }

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        // Together: the manual entry sets twenty, and one deadline after another would hold its request for
        // twenty of them while the range service is slow.
        await Task.WhenAll(request.CandidatePasswords
            .Distinct(StringComparer.Ordinal)
            .Select(password => _evaluator.PrefetchAsync(password, cancellationToken)));

        return await next();
    }
}
