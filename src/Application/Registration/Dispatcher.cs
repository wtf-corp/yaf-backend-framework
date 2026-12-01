using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Pipeline;
using YAF.Core.Results;

namespace YAF.Application.Registration;

/// <summary>
/// The built-in <see cref="IDispatcher"/>, registered per scope: the registries' generated switch picks the request's static types, and
/// <see cref="IRequestRunner.SendAsync{TRequest, TResult}"/> runs the pipeline steps that apply to the request, outermost first, around its
/// handler. Handler and middleware are resolved from the scope the dispatcher was resolved from (<c>04</c> §5 items 2–4).
/// </summary>
/// <remarks>
/// A stream query runs the "all" and "queries" steps closed over <see cref="StreamQueryRequest{TQuery}"/>. The innermost step enumerates
/// the stream handler and hands each item to the caller, asking the handler for the next one only when the caller does, so a middleware's
/// code after <c>next</c> runs once the caller has asked past the last item (<c>04</c> §5 item 5). A domain event runs no pipeline: its
/// handlers run from the scope in registration order until one fails (<c>04</c> §6).
/// </remarks>
internal sealed class Dispatcher(IServiceProvider services, ApplicationRegistrations registrations, IPipelineDescriptor pipeline)
    : IDispatcher, IRequestRunner
{
    public ValueTask<TResult> SendAsync<TResult>(IRequest<TResult> request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        foreach (var registry in registrations.Registries)
        {
            if (registry.TrySend(request, this, ct, out var result))
            {
                return result;
            }
        }

        throw new InvalidOperationException($"No registered handler registry handles request {request.GetType().FullName}.");
    }

    public IAsyncEnumerable<TItem> StreamAsync<TItem>(IStreamQuery<TItem> query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        foreach (var registry in registrations.Registries)
        {
            if (registry.TryStream(query, this, ct, out var items))
            {
                return items;
            }
        }

        throw new InvalidOperationException($"No registered handler registry handles stream query {query.GetType().FullName}.");
    }

    ValueTask<TResult> IRequestRunner.SendAsync<TRequest, TResult>(TRequest request, CancellationToken ct)
    {
        var handler = services.GetRequiredService<IRequestHandler<TRequest, TResult>>();
        var steps = registrations.Middleware.StepsFor<TRequest, TResult>(pipeline.Steps);

        // Without steps the handler runs directly: the call allocates nothing for a pipeline it does not have.
        return steps.Count == 0 ? handler.HandleAsync(request, ct) : Compose(request, steps, Handle(request, handler))(ct);
    }

    IAsyncEnumerable<TItem> IRequestRunner.StreamAsync<TQuery, TItem>(TQuery query, CancellationToken ct) =>
        StreamThroughPipelineAsync<TQuery, TItem>(query, ct);

    async ValueTask<Result> IRequestRunner.PublishAsync<TEvent>(TEvent domainEvent, CancellationToken ct)
    {
        foreach (var handler in services.GetServices<IDomainEventHandler<TEvent>>())
        {
            var result = await handler.HandleAsync(domainEvent, ct).ConfigureAwait(false);
            if (result.IsFailure)
            {
                return result;
            }
        }

        return Result.Success();
    }

    private async IAsyncEnumerable<TItem> StreamThroughPipelineAsync<TQuery, TItem>(
        TQuery query,
        [EnumeratorCancellation] CancellationToken ct)
        where TQuery : IStreamQuery<TItem>
    {
        var handler = services.GetRequiredService<IStreamQueryHandler<TQuery, TItem>>();
        var items = Channel.CreateBounded<TItem>(1);
        using var demand = new SemaphoreSlim(0);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var steps = registrations.Middleware.StepsFor<StreamQueryRequest<TQuery>, Result>(pipeline.Steps);
        var running = RunAsync(
            Compose<StreamQueryRequest<TQuery>, Result>(new StreamQueryRequest<TQuery>(query), steps, async token =>
            {
                // The caller asked for the first item by starting the enumeration; a middleware that calls next again starts over. The step
                // also stops when the caller does, whatever token the middleware passed.
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, stop.Token);
                await foreach (var item in handler.HandleAsync(query, linked.Token).WithCancellation(linked.Token).ConfigureAwait(false))
                {
                    await items.Writer.WriteAsync(item, linked.Token).ConfigureAwait(false);
                    await demand.WaitAsync(linked.Token).ConfigureAwait(false);
                }

                return Result.Success();
            }),
            items.Writer,
            stop.Token);
        try
        {
            while (await items.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                if (items.Reader.TryRead(out var item))
                {
                    yield return item;
                }

                demand.Release();
            }

            var result = await running.ConfigureAwait(false);
            if (result.IsFailure)
            {
                throw new InvalidOperationException($"The pipeline returned a failure for stream query {typeof(TQuery).FullName}: "
                    + string.Join(", ", result.Errors.Select(error => error.Code)) + ".");
            }
        }
        finally
        {
            if (!running.IsCompletedSuccessfully)
            {
                await stop.CancelAsync().ConfigureAwait(false);
                try
                {
                    await running.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // The caller stopped enumerating early; the pipeline was cancelled on its behalf.
                }
            }
        }
    }

    /// <summary>Runs the pipeline and completes the channel when it ends, so that the caller's enumeration ends too.</summary>
    private static async Task<Result> RunAsync<TItem>(RequestDelegate<Result> pipeline, ChannelWriter<TItem> writer, CancellationToken ct)
    {
        try
        {
            return await pipeline(ct).ConfigureAwait(false);
        }
        finally
        {
            writer.TryComplete();
        }
    }

    /// <summary>The handler as the innermost step of the pipeline.</summary>
    private static RequestDelegate<TResult> Handle<TRequest, TResult>(TRequest request, IRequestHandler<TRequest, TResult> handler)
        where TRequest : IRequest<TResult> =>
        token => handler.HandleAsync(request, token);

    /// <summary>
    /// Wraps <paramref name="next"/> in the closed middleware types that apply to <paramref name="request"/> (from the
    /// <see cref="MiddlewareCache"/>), outermost first. Each middleware comes from the scope, or is created with its services when not
    /// registered.
    /// </summary>
    private RequestDelegate<TResult> Compose<TRequest, TResult>(TRequest request, IReadOnlyList<Type> steps, RequestDelegate<TResult> next)
        where TRequest : IRequest<TResult>
    {
        for (var i = steps.Count - 1; i >= 0; i--)
        {
            var middleware = (IRequestMiddleware<TRequest, TResult>)ActivatorUtilities.GetServiceOrCreateInstance(services, steps[i]);
            var inner = next;
            next = token => middleware.InvokeAsync(request, inner, token);
        }

        return next;
    }
}
