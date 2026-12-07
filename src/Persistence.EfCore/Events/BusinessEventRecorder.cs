using System.Diagnostics;
using YAF.Application.BusinessEvents;
using YAF.Application.Context;
using YAF.Application.Telemetry;

namespace YAF.Persistence.EfCore.Events;

/// <summary>
/// The recorder of a context that implements <see cref="IBusinessEventsDbContext"/> (<c>05</c> §8): adds each event to the context as a row
/// of <c>yaf_business_events</c>, so that the unit of work's save writes it in its transaction and a rolled-back command stores nothing. The
/// data bag is stored as the host's <see cref="IRedactingFormatter"/> writes it, with its classified values redacted (<c>11</c> §3).
/// </summary>
/// <remarks>
/// The row gets a version 7 id, the current time, and actor, initiator, origin and correlation id from the execution context; the trace id is
/// the current activity's, or else the context's trace parent's. The tenant interceptor gives it the context's tenant on save. Recording
/// without an execution context throws <see cref="MissingExecutionContextException"/>.
/// </remarks>
/// <typeparam name="TContext">The context that stores the business events.</typeparam>
internal sealed class BusinessEventRecorder<TContext>(TContext db, IYafDbContextServices services, IRedactingFormatter formatter)
    : IBusinessEventRecorder
    where TContext : YafDbContext
{
    public void Record(BusinessEvent businessEvent)
    {
        ArgumentNullException.ThrowIfNull(businessEvent);
        var context = services.ExecutionContext.Current;
        var now = services.TimeProvider.GetUtcNow();
        db.Add(new BusinessEventRow
        {
            Id = Guid.CreateVersion7(now),
            OccurredAt = now,
            Code = businessEvent.Code,
            SubjectId = businessEvent.SubjectId,
            Data = businessEvent.Data is { } data ? formatter.Format(data) : "{}",
            Actor = Name(context.Actor.Kind, context.Actor.UserId?.Value.ToString() ?? context.Actor.Name),
            Initiator = context.Initiator is { } initiator ? Name(initiator.Kind, initiator.Id.Value.ToString()) : null,
            Origin = context.Origin,
            CorrelationId = context.CorrelationId.Value,
            TraceId = (Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.TraceId.ToHexString() : null)
                ?? (context.TraceParent is { Length: >= 35 } parent ? parent[3..35] : null),
        });
    }

    // A principal written <kind>:<id>: a user's id, a service's name or the system principal's reason; the anonymous caller has no id.
    private static string Name(PrincipalKind kind, string? id)
    {
        var name = kind switch
        {
            PrincipalKind.User => "user",
            PrincipalKind.Service => "service",
            PrincipalKind.System => "system",
            _ => "anonymous",
        };
        return id is null ? name : $"{name}:{id}";
    }
}
