using Microsoft.EntityFrameworkCore;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Protection;
using YAF.Persistence.EfCore.Specifications;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Application.Sessions.GetSession;
using YAF.Samples.Conference.Catalog.Application.Sessions.ListSpeakers;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence.DataModel;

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

    public async ValueTask<IReadOnlyList<SpeakerResponse>?> ListSpeakersAsync(SessionId session, int offset, int limit, CancellationToken ct)
    {
        var sessions = db.Sessions.AsNoTracking().Where(data => data.Id == session.Value);
        if (!await sessions.AnyAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        // The family name is stored in clear, so the store sorts and pages by it; the helper returns the encrypted members in clear (05 §6).
        var rows = await sessions
            .SelectMany(data => data.SpeakerRows)
            .OrderBy(speaker => speaker.FamilyName)
            .ThenBy(speaker => speaker.Id)
            .Skip(offset)
            .Take(limit)
            .Select(speaker => new SpeakerRow(speaker.Id, speaker.EmailProtected, speaker.GivenNameProtected, speaker.FamilyName))
            .ToUnprotectedListAsync(ct)
            .ConfigureAwait(false);
        return [.. rows.Select(row => new SpeakerResponse(SpeakerId.From(row.Id), row.Email, row.GivenName, row.FamilyName))];
    }

    public async ValueTask<IReadOnlyList<TenantId>> ListTenantsWithFinishedSessionsAsync(
        DateTimeOffset now, int offset, int limit, CancellationToken ct)
    {
        var tenants = await db.Sessions.AsNoTracking()
            .Where(SpecificationTranslator.Translate<Session.IMemento, SessionData>(new FinishedSessions(now)))
            .Select(session => session.TenantId)
            .Distinct()
            .OrderBy(tenant => tenant)
            .Skip(offset)
            .Take(limit)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return [.. tenants.Select(TenantId.From)];
    }

    // A speaker as the store reads it: the protected members hold their clear values once the helper has read them.
    private sealed record SpeakerRow(Guid Id, [property: Protected] string? Email, [property: Protected] string? GivenName, string FamilyName);
}
