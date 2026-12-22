namespace Auth.Application.Interfaces;

/// <summary>A variable that a template does not print as it was given.</summary>
/// <param name="Name">The variable.</param>
/// <param name="Expression">What changes it, as a template writes it: <c>{{ Name | split }}</c> or <c>{{ Name.first }}</c>.</param>
public sealed record ChangedVariable(string Name, string Expression);
