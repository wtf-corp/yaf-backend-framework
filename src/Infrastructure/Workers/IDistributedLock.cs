namespace YAF.Infrastructure.Workers;

/// <summary>The port through which the instances of a service agree on one holder of a name (<c>05</c> §10). A persistence package implements it
/// over the service's database.</summary>
/// <remarks>The lock keeps a second holder out while the first is healthy. It does not exclude a brief overlap: a holder cut off from the
/// database can learn of its loss after another has taken the lock, so the guarded work is idempotent.</remarks>
public interface IDistributedLock
{
    /// <summary>Tries once to take the lock of a name, without waiting for its holder.</summary>
    /// <param name="name">The name all instances share; names are compared by case, and two names are two locks.</param>
    /// <param name="ct">Cancels the attempt only; it has no effect on a lock already taken.</param>
    /// <returns>The handle of the lock, which the caller disposes to release it; <see langword="null"/> when another handle holds it, in this
    /// process or in another. An attempt that could not be made, such as when the database is unreachable, throws instead.</returns>
    ValueTask<IDistributedLockHandle?> TryAcquireAsync(string name, CancellationToken ct);
}
