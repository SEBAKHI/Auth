namespace Auth.Domain.Enums;

/// <summary>
/// What giving an application's default role to a person at their entry did (OI-293 P3). Never
/// stored: the grant row records only that the person was dealt with, and the role assignment
/// records itself.
/// </summary>
public enum DefaultMemberRoleGrantOutcome
{
    /// <summary>
    /// The person already had a grant row for the application: nothing was written, whatever
    /// became of their roles since, and whatever the application's default role is now.
    /// </summary>
    AlreadyGranted = 1,

    /// <summary>
    /// The grant row was written, and the role was assigned to the person scoped to the
    /// application: a new assignment, or an old inactive or expired one made active again.
    /// </summary>
    Given = 2,

    /// <summary>
    /// The grant row was written, and the person already held the role actively: their
    /// assignment was left exactly as it was.
    /// </summary>
    AlreadyHeld = 3
}
