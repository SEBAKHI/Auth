namespace Auth.Domain.ReadModels.Authentication;

/// <summary>
/// What one sign-in's comparison asks of the account's own attempt rows (S25, AD6).
/// </summary>
/// <param name="UserId">The account.</param>
/// <param name="CurrentAttemptId">The row this sign-in wrote or settled: never part of its own history.</param>
/// <param name="SignInAt">The sign-in's instant (UTC); every row read is older.</param>
/// <param name="BaselineSince">The start of the window the account's usual places are read from (UTC).</param>
/// <param name="FailuresSince">
/// The earliest a refused password still counts against this sign-in (UTC): an hour before it.
/// The account's last platform success after it moves the floor up.
/// </param>
/// <param name="FloodThreshold">
/// How many of the account's rows the window may hold before the search is skipped: above it
/// the rows are counted from the index alone and nothing else is read.
/// </param>
public sealed record SignInAttemptQuery(
    Guid UserId,
    Guid CurrentAttemptId,
    DateTime SignInAt,
    DateTime BaselineSince,
    DateTime FailuresSince,
    int FloodThreshold);

/// <summary>
/// The account's own attempt rows as one sign-in's comparison reads them.
/// </summary>
/// <param name="RowsInWindow">
/// The account's rows in the window, counted from the index and capped one above the
/// threshold: the count says "more than the threshold", never how many more.
/// </param>
/// <param name="Flooded">
/// True when the window held more rows than the threshold: nothing else was read, and the
/// two lists below are empty because they were not searched.
/// </param>
/// <param name="FailuresAfterFloor">
/// Refused passwords (wrong password, account locked, source locked) after the floor, capped at three.
/// </param>
/// <param name="BaselineAddresses">
/// The distinct addresses of the account's recent platform successes, newest first, at most 200
/// of the latest 500 rows.
/// </param>
public sealed record SignInAttemptEvidence(
    int RowsInWindow,
    bool Flooded,
    int FailuresAfterFloor,
    IReadOnlyList<string> BaselineAddresses);
