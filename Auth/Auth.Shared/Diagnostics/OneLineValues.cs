using Serilog.Core;
using Serilog.Data;
using Serilog.Events;

namespace Auth.Shared.Diagnostics;

/// <summary>
/// Keeps an event on its own line (OI-288): every text value of it is written without the characters that end or hide
/// a line, and cut at <see cref="Longest"/>. Both hosts' loggers carry it, so no call has to remember it.
/// </summary>
/// <remarks>
/// An event that names no source is the start-up's own and stays as it is: an operator copies a public key from one
/// and reads a warning of several lines in another. Every logger of a class names its source. The text of an
/// exception is not a value and stays as it is too: it has lines by nature.
/// </remarks>
public sealed class OneLineValues : LogEventPropertyValueRewriter<object?>, ILogEventEnricher
{
    /// <summary>The longest a value is written; the rest is cut.</summary>
    public const int Longest = 1024;

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        if (!logEvent.Properties.ContainsKey(Constants.SourceContextPropertyName))
        {
            return;
        }

        foreach (var (name, value) in logEvent.Properties.ToArray())
        {
            if (Visit(null, value) is var shown && shown != value)
            {
                logEvent.AddOrUpdateProperty(new LogEventProperty(name, shown));
            }
        }
    }

    protected override LogEventPropertyValue VisitScalarValue(object? state, ScalarValue scalar) =>
        scalar.Value is string text && LoggedRequest.OneLine(text, Longest) is var shown && shown != text
            ? new ScalarValue(shown)
            : scalar;

    /// <summary>The keys too, which the base leaves as they are; two that read the same afterwards are one.</summary>
    protected override LogEventPropertyValue VisitDictionaryValue(object? state, DictionaryValue dictionary) =>
        new DictionaryValue(dictionary.Elements
            .Select(entry => KeyValuePair.Create((ScalarValue)Visit(state, entry.Key), Visit(state, entry.Value)))
            .DistinctBy(entry => entry.Key));
}
