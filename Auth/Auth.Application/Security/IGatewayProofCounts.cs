namespace Auth.Application.Security;

/// <summary>
/// The requests that carried the API Gateway's proof of their client address in the last ten minutes, and how
/// many of those proofs did not verify (OI-332 PR 2, decided 2026-12-19). A request without a proof is never
/// counted, so the numbers speak for the gateway alone.
/// </summary>
public interface IGatewayProofCounts
{
    /// <summary>The proofs that did not verify, and every proof counted, over the current minute and the nine before it.</summary>
    (int Failed, int Total) LastTenMinutes();
}
