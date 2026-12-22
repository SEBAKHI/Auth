using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Auth.Application.Notifications;

namespace Auth.Infrastructure.Notifications.Finishing;

/// <summary>
/// The codes and links of one rendering, and the random markers that stand in for them while the templates
/// run. A condition or a filter works on the marker, so nothing it does can tell one value from another.
/// </summary>
internal sealed class MessageSecrets
{
    /// <summary>26 to the power of 28 is more than 128 bits.</summary>
    private const int MarkerLength = 28;

    /// <summary>One length for every number, so that none is the start of another.</summary>
    private const int NumberLength = 4;

    private const string Letters = "abcdefghijklmnopqrstuvwxyz";

    private readonly Regex _marker;
    private readonly Regex _numbered;

    public MessageSecrets(IReadOnlyDictionary<string, object?> variables)
    {
        var given = new Dictionary<string, object?>(variables, StringComparer.Ordinal);
        var all = new List<Secret>();
        foreach (var name in SecretVariables.Links.Concat(SecretVariables.Codes))
        {
            var value = Convert.ToString(variables.GetValueOrDefault(name), CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(value))
            {
                var secret = new Secret(name, value, RandomNumberGenerator.GetString(Letters, MarkerLength), SecretVariables.Links.Contains(name));
                given[name] = secret.Marker;
                all.Add(secret);
            }
        }

        All = all;
        Variables = given;

        // Markers are letters only. With none, the pattern matches nothing.
        var any = all.Count == 0 ? "(?!)" : string.Join('|', all.Select(secret => secret.Marker));
        _marker = new Regex(any);
        _numbered = new Regex($"(?<marker>{any})(?<number>[a-z]{{{NumberLength}}})");
    }

    /// <summary>The values that are not empty, the links first.</summary>
    public IReadOnlyList<Secret> All { get; }

    /// <summary>What the templates are rendered with.</summary>
    public IReadOnlyDictionary<string, object?> Variables { get; }

    /// <summary>Gives every marker in the text a number of its own, so that each one can be accounted for.</summary>
    public string Number(string text)
    {
        var count = 0;
        return _marker.Replace(text, marker => marker.Value + InLetters(count++));
    }

    /// <summary>Whether any of the values is in the text.</summary>
    public bool AreIn(string text) => _marker.IsMatch(text);

    public string WithoutNumbers(string numbered) => _numbered.Replace(numbered, at => at.Groups["marker"].Value);

    public IEnumerable<Occurrence> Find(string numbered) =>
        _numbered.Matches(numbered).Select(at => new Occurrence(
            All.First(secret => secret.Marker == at.Groups["marker"].Value), at.Groups["number"].Value, at.Index, at.Index + at.Length));

    /// <summary>Puts the values in. Called on a finished message only.</summary>
    public string Fill(string text, Func<string, string> encode) =>
        _marker.Replace(text, at => encode(All.First(secret => secret.Marker == at.Value).Value));

    private static string InLetters(int number)
    {
        var letters = new char[NumberLength];
        for (var i = NumberLength - 1; i >= 0; i--, number /= Letters.Length)
        {
            letters[i] = Letters[number % Letters.Length];
        }

        return new string(letters);
    }

    /// <summary>One value and the marker that stands in for it.</summary>
    public sealed record Secret(string Name, string Value, string Marker, bool IsLink);

    /// <summary>One numbered marker in a text, from its first letter to just after its number.</summary>
    public readonly record struct Occurrence(Secret Secret, string Number, int From, int To);
}
