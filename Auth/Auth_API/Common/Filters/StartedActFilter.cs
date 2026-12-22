using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Auth_API.Common.Filters;

/// <summary>
/// An act that has started is finished and recorded, even when its caller leaves (OI-341). Every action
/// of a request that is not a read receives <see cref="CancellationToken.None"/> in place of the token
/// that is cancelled when the connection closes, so neither what it saves, nor its audit row, nor its
/// message depends on the caller waiting for the answer. A read still stops with its caller, and so do
/// the actions marked <see cref="StopsWithItsCallerAttribute"/>, each for the reason it names.
/// </summary>
/// <remarks>
/// <para>
/// It runs after model binding, so a request whose body never arrived whole has started nothing and is
/// dropped as before. Every wait inside an act ends by itself, so an act without a caller ends too: the SQL
/// command timeout, the Argon2id gate's second, the outside calls' deadlines, and the secrets file's lock,
/// held only while one change reads and writes the file, whose wait for another process has a deadline.
/// </para>
/// <para>
/// At the action, not in the MediatR pipeline: MediatR reads a behavior's <c>next(CancellationToken.None)</c>
/// as "no token given", and hands the handler the request's own.
/// </para>
/// </remarks>
public sealed class StartedActFilter : IActionFilter
{
    /// <summary>
    /// Registers the filter for every controller. Called by Program.cs, and by the test that proves it on
    /// a real server, so the two cannot differ.
    /// </summary>
    public static void Register(MvcOptions options) => options.Filters.Add<StartedActFilter>();

    /// <inheritdoc />
    public void OnActionExecuting(ActionExecutingContext context)
    {
        var method = context.HttpContext.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method)
            || context.ActionDescriptor.EndpointMetadata.OfType<StopsWithItsCallerAttribute>().Any())
        {
            return;
        }

        foreach (var parameter in context.ActionDescriptor.Parameters)
        {
            if (parameter.ParameterType == typeof(CancellationToken))
            {
                context.ActionArguments[parameter.Name] = CancellationToken.None;
            }
        }
    }

    /// <inheritdoc />
    public void OnActionExecuted(ActionExecutedContext context)
    {
    }
}
