using Microsoft.EntityFrameworkCore;
using YAF.Application.UnitOfWork;
using YAF.Persistence.EfCore;
using YAF.Samples.Conference.Registrations.Application.Registrations;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Registrations.Infrastructure.Repositories;

/// <summary>Stores registrations through their data class; the unit of work saves (05 §3).</summary>
internal sealed class RegistrationRepository
    : AggregateRepository<Registration, RegistrationId, RegistrationData, Registration.IMemento>, IRegistrationRepository
{
    private readonly RegistrationsDbContext _db;

    /// <summary>Initializes a new instance of the <see cref="RegistrationRepository"/> class.</summary>
    /// <param name="db">The context of the scope.</param>
    /// <param name="tracker">The tracker of the scope, which the unit of work reads.</param>
    public RegistrationRepository(RegistrationsDbContext db, IAggregateTracker tracker)
        : base(db, tracker) => _db = db;

    // A registration has no children.
    protected override IQueryable<RegistrationData> WithChildren(IQueryable<RegistrationData> source) => source;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<RegistrationId>> ListOpenOfSessionAsync(
        SessionId sessionId, RegistrationId? after, int limit, CancellationToken ct)
    {
        // The tenant's query filter and row-level security keep to the caller's tenant; the index over (tenant_id, session_id, status) serves it.
        var open = _db.Registrations.AsNoTracking()
            .Where(registration => registration.SessionId == sessionId
                && (registration.Status == RegistrationStatus.Pending || registration.Status == RegistrationStatus.Confirmed));
        if (after is { } last)
        {
            // The database compares the ids, so a page starts after the last id read however many registrations were cancelled since.
            var lastId = last.Value;
            open = open.Where(registration => registration.Id.CompareTo(lastId) > 0);
        }

        var ids = await open
            .OrderBy(registration => registration.Id)
            .Take(limit)
            .Select(registration => registration.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return [.. ids.Select(RegistrationId.From)];
    }
}
