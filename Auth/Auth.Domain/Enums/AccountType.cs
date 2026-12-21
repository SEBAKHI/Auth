namespace Auth.Domain.Enums;

/// <summary>
/// Whose account it is. It sorts the console's lists of accounts and nothing else: it grants no
/// permission, reaches no token and no application, and no rule of access reads it.
/// </summary>
/// <remarks>The numbers are what <c>Users.AccountType</c> stores.</remarks>
public enum AccountType
{
    /// <summary>The company's own team: whoever an administrator created, or gave a permission on the platform.</summary>
    Team = 1,

    /// <summary>A person who uses the applications: whoever signed up, was invited, or came from Google or Apple.</summary>
    User = 2
}
