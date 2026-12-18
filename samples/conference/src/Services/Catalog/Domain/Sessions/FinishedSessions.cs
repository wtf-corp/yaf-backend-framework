using System.Linq.Expressions;
using YAF.Domain.Specifications;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions;

/// <summary>
/// The sessions that <see cref="Session.Close"/> accepts at <paramref name="now"/>: published, scheduled and ended by then. Written against
/// the memento, so that a store can translate it into its query.
/// </summary>
/// <param name="now">The current time.</param>
public sealed class FinishedSessions(DateTimeOffset now) : Specification<Session.IMemento>
{
    /// <inheritdoc />
    public override Expression<Func<Session.IMemento, bool>> ToExpression() =>
        session => session.Status == SessionStatus.Published && session.Schedule != null && session.Schedule.End <= now;
}
