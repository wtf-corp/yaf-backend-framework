using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Infrastructure.Workers;

namespace YAF.Persistence.EfCore.Workers;

// The lease rows of yaf_leases as the distributed lock (07 §4; 05 §10; plan 0032, T53). Every handle is a holder of its own, so a second
// attempt in one process is refused as one of another instance is. A statement changes a row only while it is the holder's or expired, by the
// instance's clock. Each attempt runs in a scope, as the system principal, and a transaction of its own. A lease holds for 30 seconds from the
// moment it was asked for, so the handle never relies on it longer than the row says, and is renewed every 10: it survives one failed renewal,
// not two. The statements are LINQ, so no provider's SQL is here. Registered as a singleton that takes no scoped service.
internal sealed class LeaseDistributedLock<TContext>(IServiceScopeFactory scopes, TimeProvider time) : IDistributedLock
    where TContext : YafDbContext
{
    private const string Origin = "singleton-lease";

    // The length of the column (LeasesModel).
    private const int NameMaxLength = 200;

    // SQLSTATE of a unique violation (PostgreSQL unique_violation).
    private const string UniqueViolation = "23505";

    private static readonly TimeSpan s_lease = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan s_renewEvery = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _time = time;

    public async ValueTask<IDistributedLockHandle?> TryAcquireAsync(string name, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (name.Length > NameMaxLength)
        {
            throw new ArgumentException($"The name of a lock has at most {NameMaxLength} characters; this one has {name.Length}.", nameof(name));
        }

        var holder = Guid.CreateVersion7(_time.GetUtcNow()).ToString("N");
        var asked = _time.GetTimestamp();
        return await InTransactionAsync((leases, token) => TryTakeAsync(leases, name, holder, token), ct).ConfigureAwait(false)
            ? new Handle(this, name, holder, asked)
            : null;
    }

    private async Task<bool> TryTakeAsync(DbContext db, string name, string holder, CancellationToken ct)
    {
        if (await TryRenewAsync(db, name, holder, ct).ConfigureAwait(false))
        {
            return true;
        }

        // Another holds the row. Without this read every instance that waits would fail an insert, and the database log it, at every attempt.
        if (await db.Set<LeaseRow>().AnyAsync(row => row.Name == name, ct).ConfigureAwait(false))
        {
            return false;
        }

        var now = _time.GetUtcNow();
        db.Add(new LeaseRow { Name = name, Holder = holder, ExpiresAt = now + s_lease, RenewedAt = now });
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is DbException { SqlState: UniqueViolation })
        {
            // Another contender inserted the row first.
            return false;
        }
    }

    // Takes or renews a row that is the holder's or expired; false when there is none.
    private async Task<bool> TryRenewAsync(DbContext db, string name, string holder, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var expiresAt = now + s_lease;
        return await db.Set<LeaseRow>()
            .Where(row => row.Name == name && (row.Holder == holder || row.ExpiresAt <= now))
            .ExecuteUpdateAsync(
                row => row.SetProperty(lease => lease.Holder, holder)
                    .SetProperty(lease => lease.ExpiresAt, expiresAt)
                    .SetProperty(lease => lease.RenewedAt, now),
                ct)
            .ConfigureAwait(false) == 1;
    }

    private static async Task<bool> ReleaseAsync(DbContext db, string name, string holder, CancellationToken ct)
        => await db.Set<LeaseRow>().Where(row => row.Name == name && row.Holder == holder).ExecuteDeleteAsync(ct).ConfigureAwait(false) == 1;

    // Runs the work on a context and in a transaction of its own, which is committed when the work returns true, inside the context's
    // execution strategy.
    private async Task<bool> InTransactionAsync(Func<DbContext, CancellationToken, Task<bool>> work, CancellationToken ct)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var seed = new ExecutionContextSeed(null, Principal.System(Origin), null, CorrelationId.New(), Origin);
            using (scope.ServiceProvider.GetRequiredService<IExecutionContextScopeFactory>().Begin(seed))
            {
                var db = scope.ServiceProvider.GetRequiredService<TContext>();
                return await db.Database.CreateExecutionStrategy().ExecuteAsync(
                    async token =>
                    {
                        db.ChangeTracker.Clear();
                        var transaction = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                        await using (transaction.ConfigureAwait(false))
                        {
                            if (!await work(db, token).ConfigureAwait(false))
                            {
                                return false;
                            }

                            await transaction.CommitAsync(token).ConfigureAwait(false);
                            return true;
                        }
                    },
                    ct).ConfigureAwait(false);
            }
        }
    }

    // Renews until it is disposed or lost. The source of Lost cancels itself at the expiry, on the clock of the lock, and a renewal moves that
    // moment; so a renewal that fails or hangs never keeps a holder past its lease.
    private sealed class Handle : IDistributedLockHandle
    {
        private readonly LeaseDistributedLock<TContext> _owner;
        private readonly string _name;
        private readonly string _holder;
        private readonly CancellationTokenSource _lost;
        private readonly CancellationTokenSource _ended;
        private readonly Task _renewing;
        private int _disposed;

        public Handle(LeaseDistributedLock<TContext> owner, string name, string holder, long asked)
        {
            (_owner, _name, _holder) = (owner, name, holder);
            _lost = new CancellationTokenSource(Left(asked, s_lease), owner._time);
            Lost = _lost.Token;
            _ended = CancellationTokenSource.CreateLinkedTokenSource(Lost);
            _renewing = RenewAsync(asked, _ended.Token);
        }

        public CancellationToken Lost { get; }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            await _ended.CancelAsync().ConfigureAwait(false);
            await _renewing.ConfigureAwait(false);

            // A release is no loss, so the expiry no longer cancels the token.
            _lost.CancelAfter(Timeout.InfiniteTimeSpan);
            _ended.Dispose();
            _lost.Dispose();
            await _owner.InTransactionAsync((db, token) => ReleaseAsync(db, _name, _holder, token), CancellationToken.None).ConfigureAwait(false);
        }

        private async Task RenewAsync(long asked, CancellationToken ended)
        {
            while (true)
            {
                await Task.Delay(Left(asked, s_renewEvery), _owner._time, ended).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (ended.IsCancellationRequested)
                {
                    return;
                }

                asked = _owner._time.GetTimestamp();
                try
                {
                    if (!await _owner.InTransactionAsync((db, token) => _owner.TryRenewAsync(db, _name, _holder, token), ended).ConfigureAwait(false))
                    {
                        // The row is gone or another's, whose clock is ahead.
                        await _lost.CancelAsync().ConfigureAwait(false);
                        return;
                    }

                    _lost.CancelAfter(Left(asked, s_lease));
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // Tried again at the next renewal, until the lease expires; EF Core logs the failed command.
                }
            }
        }

        private TimeSpan Left(long since, TimeSpan of)
        {
            var left = of - _owner._time.GetElapsedTime(since);
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }
}
