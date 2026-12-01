using System.Collections.Concurrent;
using YAF.Application.Pipeline;

namespace YAF.Application.Registration;

/// <summary>
/// The closed middleware types of the pipeline steps that apply to a request type, worked out on the first call for that request and
/// result type and reused afterwards, so that the dispatcher closes no generic type per call (<c>04</c> §5). Held by the singleton
/// <see cref="ApplicationRegistrations"/> rather than in static state. The middleware themselves are still resolved from the caller's scope
/// on every call: one not registered as a service is created with its services each time.
/// </summary>
internal sealed class MiddlewareCache
{
    private readonly ConcurrentDictionary<(Type Request, Type Result), Entry> _entries = new();

    /// <summary>Gets the closed middleware types of the steps that apply to <typeparamref name="TRequest"/>, outermost first.</summary>
    /// <remarks>
    /// An entry is worked out again when it was made from another list of steps: the pipeline of one registration can still change between
    /// two service providers built from it.
    /// </remarks>
    /// <param name="steps">The pipeline's steps, outermost first.</param>
    /// <typeparam name="TRequest">The request type.</typeparam>
    /// <typeparam name="TResult">The request's result type.</typeparam>
    /// <returns>The same list for every call with the same request type and steps.</returns>
    public IReadOnlyList<Type> StepsFor<TRequest, TResult>(IReadOnlyList<PipelineStep> steps)
        where TRequest : IRequest<TResult>
    {
        var key = (typeof(TRequest), typeof(TResult));
        if (!_entries.TryGetValue(key, out var entry) || !ReferenceEquals(entry.Source, steps))
        {
            entry = new Entry(steps, Close<TRequest, TResult>(steps));
            _entries[key] = entry;
        }

        return entry.Middleware;
    }

    /// <summary>Closes the open generic steps over the request and result, and leaves out the steps scoped to the other request kind and
    /// the closed middleware of other requests.</summary>
    private static Type[] Close<TRequest, TResult>(IReadOnlyList<PipelineStep> steps)
        where TRequest : IRequest<TResult>
    {
        var middleware = new List<Type>(steps.Count);
        foreach (var step in steps)
        {
            var applies = step.AppliesTo switch
            {
                PipelineScope.Commands => typeof(ICommand<TResult>).IsAssignableFrom(typeof(TRequest)),
                PipelineScope.Queries => typeof(IQuery<TResult>).IsAssignableFrom(typeof(TRequest)),
                _ => true,
            };
            if (!applies)
            {
                continue;
            }

            var type = step.Middleware.IsGenericTypeDefinition
                ? step.Middleware.MakeGenericType(typeof(TRequest), typeof(TResult))
                : step.Middleware;
            if (typeof(IRequestMiddleware<TRequest, TResult>).IsAssignableFrom(type))
            {
                middleware.Add(type);
            }
        }

        return [.. middleware];
    }

    private sealed record Entry(IReadOnlyList<PipelineStep> Source, IReadOnlyList<Type> Middleware);
}
