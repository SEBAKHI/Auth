using Auth.Application.Interfaces;
using Fluid;
using Fluid.Ast;

namespace Auth.Infrastructure.Notifications.Liquid;

/// <summary>Finds the variables of a parsed template that are not printed as they were given.</summary>
internal sealed class ChangedVariableFinder : AstVisitor
{
    /// <summary>What these make holds every letter of what they are given, in its order.</summary>
    private static readonly HashSet<string> Keeping = new(StringComparer.Ordinal)
    {
        "raw", "escape", "escape_once", "strip", "lstrip", "rstrip", "strip_html", "strip_newlines", "newline_to_br", "url_encode",
        "downcase", "append", "prepend", "default",
    };

    private readonly List<ChangedVariable> _found = [];

    /// <summary>The first filter, of those that change a text, that the expression being visited goes through.</summary>
    private string? _filter;

    private ChangedVariableFinder()
    {
    }

    public static IReadOnlyList<ChangedVariable> Find(IFluidTemplate template)
    {
        var finder = new ChangedVariableFinder();
        finder.VisitTemplate(template);
        return finder._found;
    }

    protected override Expression VisitFilterExpression(FilterExpression filterExpression)
    {
        var next = _filter;
        _filter = Keeping.Contains(filterExpression.Name) ? next : filterExpression.Name;
        Visit(filterExpression.Input);
        _filter = next;

        // What a filter is given beside its input can be in what it makes: append, for one.
        foreach (var parameter in filterExpression.Parameters)
        {
            Visit(parameter.Expression);
        }

        return filterExpression;
    }

    protected override Expression VisitMemberExpression(MemberExpression memberExpression)
    {
        var segments = memberExpression.Segments;
        if (segments[0] is IdentifierSegment { Identifier: var name })
        {
            if (segments.Count > 1)
            {
                var property = segments[1] is IdentifierSegment { Identifier: var written } ? $".{written}" : "[...]";
                _found.Add(new ChangedVariable(name, $"{{{{ {name}{property} }}}}"));
            }
            else if (_filter is not null)
            {
                _found.Add(new ChangedVariable(name, $"{{{{ {name} | {_filter} }}}}"));
            }
        }

        return memberExpression;
    }
}
