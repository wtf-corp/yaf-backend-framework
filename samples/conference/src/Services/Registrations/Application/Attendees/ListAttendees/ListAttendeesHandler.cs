using YAF.Application;
using YAF.Core.Results;

namespace YAF.Samples.Conference.Registrations.Application.Attendees.ListAttendees;

/// <summary>
/// Reads one page of the attendees from the read model, asking for one more than the page holds to know whether more follow. The query
/// transaction around it, with the request's tenant set, is the pipeline's (04 §3).
/// </summary>
internal sealed class ListAttendeesHandler(IAttendeeReadModel attendees)
    : IRequestHandler<ListAttendeesQuery, Result<ListAttendeesResponse>>
{
    public async ValueTask<Result<ListAttendeesResponse>> HandleAsync(ListAttendeesQuery request, CancellationToken ct)
    {
        var offset = Math.Max(0, request.Offset);
        var limit = Math.Clamp(request.Limit, 1, ListAttendeesQuery.MaxLimit);
        var page = await attendees.ListAsync(offset, limit + 1, ct).ConfigureAwait(false);
        return new ListAttendeesResponse([.. page.Take(limit)], page.Count > limit);
    }
}
