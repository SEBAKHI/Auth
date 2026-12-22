namespace Auth.Application.Notifications;

/// <summary>
/// The message variables whose value opens an account to whoever reads it. No template and no layout is ever
/// given one of them: they are given a marker, and the value is put in when the message is finished. A new
/// variable is sorted into secret or not by <c>SecretVariablesTests</c>.
/// </summary>
public static class SecretVariables
{
    /// <summary>Links that sign in, reset or join by themselves: they may be the address of a link.</summary>
    public static IReadOnlyList<string> Links { get; } = ["ResetLink", "InvitationLink"];

    /// <summary>What a person types: these stand in the text only.</summary>
    public static IReadOnlyList<string> Codes { get; } = ["OtpCode", "InvitationToken"];

    public static bool IsSecret(string name) => Links.Contains(name) || Codes.Contains(name);
}
