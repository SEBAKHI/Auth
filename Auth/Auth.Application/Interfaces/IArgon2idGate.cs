namespace Auth.Application.Interfaces;

/// <summary>
/// The server's one gate on concurrent Argon2id work (OI-329, owner decision D5 (a)): no more requests
/// that run Argon2id at once than the machine has processors, a short queue behind them, and a wait of a
/// second at most. A property of the machine, not a setting. One per API process; the API implements it.
/// </summary>
/// <remarks>
/// Every request marked <see cref="Common.Argon2id.IArgon2idWork"/> takes one permit before its handler
/// runs (<see cref="Behaviors.Argon2idGateBehavior{TRequest,TResponse}"/>). Past the queue or the wait the
/// request is refused, so under a flood some people are asked to try again a moment later instead of the
/// whole server slowing down.
/// </remarks>
public interface IArgon2idGate
{
    /// <summary>What a refused request is told to wait: the queue drains in less than this.</summary>
    TimeSpan RetryAfter { get; }

    /// <summary>
    /// Takes one permit, waiting in the queue while every permit is held. Dispose the permit when the
    /// request's handler returns or throws.
    /// </summary>
    /// <param name="cancellationToken">
    /// The request's own cancellation, thrown as it is: a caller who leaves is never answered as refused.
    /// </param>
    /// <returns>The permit; null when the queue is full, or the wait ended with the request still there.</returns>
    ValueTask<IDisposable?> TryEnterAsync(CancellationToken cancellationToken);
}
