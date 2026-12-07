using Auth.Domain.Events;
using Auth.Domain.ReadModels.Authentication;

namespace Auth.Application.Features.Authentication.SignInRisk;

/// <summary>
/// Everything one sign-in's comparison has read, before any rule runs (S25, AD5, AD6).
/// </summary>
/// <param name="SignIn">The sign-in, as the builder published it.</param>
/// <param name="OtherSessionActivityKnown">Whether the account's other sessions were read.</param>
/// <param name="OtherSessionActivity">The latest activity of the account's other live sessions; null when there is none.</param>
/// <param name="Attempts">The account's attempt rows; null when they were not read (no row id, a failure, the deadline).</param>
/// <param name="DormancyDays">The dormancy window in force, in days.</param>
public sealed record SignInRiskInput(
    SignInSucceededEvent SignIn,
    bool OtherSessionActivityKnown,
    DateTime? OtherSessionActivity,
    SignInAttemptEvidence? Attempts,
    int DormancyDays);
