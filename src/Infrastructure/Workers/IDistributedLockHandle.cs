namespace YAF.Infrastructure.Workers;

/// <summary>A lock held through <see cref="IDistributedLock.TryAcquireAsync"/>, until it is disposed or lost.</summary>
/// <remarks>Disposing the handle releases the lock, so another caller can take it at once. Dispose it also after <see cref="Lost"/> was cancelled:
/// it then releases nothing that another holder has taken since. Disposing it twice does nothing more.</remarks>
public interface IDistributedLockHandle : IAsyncDisposable
{
    /// <summary>Gets a token that is cancelled when the lock can no longer be relied on before it was released, such as when a lease expired
    /// without being renewed or the connection that held the lock broke.</summary>
    /// <remarks>Once it is cancelled, the caller is no longer the holder and another may be: stop the guarded work at once. A lost lock does not
    /// come back; dispose the handle and acquire the lock again. The signal can come after another caller took the lock. Releasing the lock by
    /// disposal is not a loss and does not cancel the token.</remarks>
    CancellationToken Lost { get; }
}
