using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using YAF.Application.UnitOfWork;
using YAF.Core.Results;

namespace YAF.Persistence.EfCore.UnitOfWork;

/// <summary>
/// Runs a query's work in one transaction of <typeparamref name="TContext"/> whose first statement is <c>SET TRANSACTION READ ONLY</c>
/// (<c>04</c> §3, <c>05</c> §4): the store refuses any write, and the work sees one snapshot. The transaction is never committed; it is
/// rolled back when the work ends, also when it fails or throws.
/// </summary>
/// <remarks>
/// When interceptors added to the context's options implement <see cref="IQueryTransactionInterceptor"/>, they are told of the transaction
/// and send the access mode with its first command; otherwise the query transaction sends <c>SET TRANSACTION READ ONLY</c> itself.
/// <para>
/// <see cref="ExecuteAsync{TResult}"/> runs inside the store's execution strategy, which may run a work again after a transient failure. A
/// stream is never run again, since its items have been returned. Work that starts while the context is in a transaction already, such
/// as a query of a domain event handler in a unit of work, runs in that transaction.
/// </para>
/// </remarks>
/// <typeparam name="TContext">The unit-of-work context of the service.</typeparam>
internal sealed class EfQueryTransaction<TContext>(TContext db) : IQueryTransaction
    where TContext : YafDbContext
{
    public async ValueTask<TResult> ExecuteAsync<TResult>(Func<CancellationToken, ValueTask<TResult>> work, CancellationToken ct)
        where TResult : IResult
    {
        ArgumentNullException.ThrowIfNull(work);
        if (db.Database.CurrentTransaction is not null)
        {
            return await work(ct).ConfigureAwait(false);
        }

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(
            async token =>
            {
                var transaction = await BeginReadOnlyAsync(token).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    return await work(token).ConfigureAwait(false);
                }
            },
            ct).ConfigureAwait(false);
    }

    public async IAsyncEnumerable<TItem> Stream<TItem>(
        Func<CancellationToken, IAsyncEnumerable<TItem>> work,
        [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (db.Database.CurrentTransaction is not null)
        {
            await foreach (var item in work(ct).WithCancellation(ct).ConfigureAwait(false))
            {
                yield return item;
            }

            yield break;
        }

        var step = new StreamStepStrategy(db);
        var transaction = await step.ExecuteAsync(BeginReadOnlyAsync, ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            var items = work(ct).GetAsyncEnumerator(ct);
            await using (items.ConfigureAwait(false))
            {
                while (await step.ExecuteAsync(_ => items.MoveNextAsync().AsTask(), ct).ConfigureAwait(false))
                {
                    yield return items.Current;
                }
            }
        }
    }

    // Disposing the transaction without a commit rolls it back.
    private async Task<IDbContextTransaction> BeginReadOnlyAsync(CancellationToken ct)
    {
        var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            var told = false;
            foreach (var interceptor in QueryTransactionInterceptors())
            {
                interceptor.QueryTransactionStarted(transaction.GetDbTransaction());
                told = true;
            }

            if (!told)
            {
                await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct).ConfigureAwait(false);
            }

            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // The interceptors added to the context's options with AddInterceptors that send the access mode themselves (plan 0018, research §14).
    private IEnumerable<IQueryTransactionInterceptor> QueryTransactionInterceptors()
        => db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.Interceptors?.OfType<IQueryTransactionInterceptor>() ?? [];

    // Runs one step of a stream as an execution strategy that never retries. While it runs, the context's own strategy runs the step's
    // commands in the open transaction instead of refusing them, as it does inside any outer strategy.
    private sealed class StreamStepStrategy(DbContext context) : ExecutionStrategy(context, 0, TimeSpan.Zero)
    {
        protected override bool ShouldRetryOn(Exception exception) => false;
    }
}
