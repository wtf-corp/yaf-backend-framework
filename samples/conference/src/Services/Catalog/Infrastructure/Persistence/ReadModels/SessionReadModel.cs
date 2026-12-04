using Microsoft.EntityFrameworkCore;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Application.Sessions.GetSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Infrastructure.Persistence.ReadModels;

/// <summary>Reads sessions for the queries, with projections that track nothing (05 §3).</summary>
internal sealed class SessionReadModel(CatalogDbContext db) : ISessionReadModel
{
    public async ValueTask<GetSessionResponse?> GetAsync(SessionId id, CancellationToken ct)
    {
        // The store reads the format and the currency through their converters; their codes are taken here.
        var row = await db.Sessions.AsNoTracking()
            .Where(session => session.Id == id.Value)
            .Select(session => new { session.Title, session.Capacity, session.Format, session.Price.Amount, session.Price.Currency })
            .SingleOrDefaultAsync(ct)
            .ConfigureAwait(false);
        return row is null ? null : new GetSessionResponse(id, row.Title, row.Capacity, row.Format.Code, row.Amount, row.Currency.Code);
    }

    public async ValueTask<int> CountAsync(CancellationToken ct) => await db.Sessions.CountAsync(ct).ConfigureAwait(false);

    public async ValueTask<IReadOnlyList<GetSessionResponse>> ListPublishedAsync(int offset, int limit, CancellationToken ct)
    {
        var rows = await db.Sessions.AsNoTracking()
            .Where(session => session.Status == SessionStatus.Published)
            .OrderBy(session => session.Title)
            .ThenBy(session => session.Id)
            .Skip(offset)
            .Take(limit)
            .Select(session => new { session.Id, session.Title, session.Capacity, session.Format, session.Price.Amount, session.Price.Currency })
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return [.. rows.Select(row => new GetSessionResponse(
            SessionId.From(row.Id), row.Title, row.Capacity, row.Format.Code, row.Amount, row.Currency.Code))];
    }
}
