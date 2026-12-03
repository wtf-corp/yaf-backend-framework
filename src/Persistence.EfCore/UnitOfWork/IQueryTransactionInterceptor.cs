using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace YAF.Persistence.EfCore.UnitOfWork;

/// <summary>
/// An interceptor of a database provider that sends the read-only access mode of a query transaction itself, with the first command of the
/// transaction, so that the access mode costs no round trip of its own (<c>04</c> §3, <c>05</c> §11).
/// </summary>
/// <remarks>
/// The query transaction looks for implementations among the interceptors added to the options of its context with
/// <c>AddInterceptors</c>; an <see cref="IInterceptor"/> registered as an application service is not found. It tells each one it finds of the
/// transaction it began, and then sends no statement of its own. When it finds none, it sends <c>SET TRANSACTION READ ONLY</c> itself, so
/// the transaction is read-only either way. An implementation must therefore make the first command it sees in
/// <see cref="QueryTransactionStarted"/>'s transaction set the access mode to read-only before anything else runs in it; if it cannot, the
/// transaction stays writable.
/// </remarks>
public interface IQueryTransactionInterceptor : IInterceptor
{
    /// <summary>
    /// Called by the query transaction right after it began <paramref name="transaction"/>, before the work runs any command in it. The
    /// first command sent in the transaction then has to set its access mode to read-only.
    /// </summary>
    /// <param name="transaction">The provider's transaction that the query transaction began; it is never committed.</param>
    void QueryTransactionStarted(DbTransaction transaction);
}
