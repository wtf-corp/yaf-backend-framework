using Microsoft.EntityFrameworkCore;
using YAF.Samples.Conference.Registrations.Application.Registrations;
using YAF.Samples.Conference.Registrations.Application.Registrations.GetRegistration;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;

namespace YAF.Samples.Conference.Registrations.Infrastructure.ReadModels;

/// <summary>
/// Reads registrations for the queries, with projections that track nothing (05 §3). The tenant filter and row-level security limit it to
/// the caller's tenant (05 §4). A registration holds no personal data, so nothing is unprotected.
/// </summary>
internal sealed class RegistrationReadModel(RegistrationsDbContext db) : IRegistrationReadModel
{
    public async ValueTask<GetRegistrationResponse?> GetAsync(RegistrationId id, CancellationToken ct)
    {
        var row = await db.Registrations.AsNoTracking()
            .Where(registration => registration.Id == id.Value)
            .Select(registration => new { registration.AttendeeId, registration.SessionId, registration.Status, registration.Reason })
            .SingleOrDefaultAsync(ct)
            .ConfigureAwait(false);
        return row is null ? null : new GetRegistrationResponse(id, row.AttendeeId, row.SessionId, row.Status, row.Reason);
    }
}
