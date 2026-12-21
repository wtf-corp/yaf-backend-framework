using Microsoft.EntityFrameworkCore;
using YAF.Persistence.EfCore.Protection;
using YAF.Samples.Conference.Registrations.Application.Attendees;
using YAF.Samples.Conference.Registrations.Application.Attendees.GetAttendee;
using YAF.Samples.Conference.Registrations.Application.Attendees.ListAttendees;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;

namespace YAF.Samples.Conference.Registrations.Infrastructure.ReadModels;

/// <summary>
/// Reads attendees for the queries, with projections that track nothing; the helpers return the protected members in clear (05 §3, §6).
/// </summary>
internal sealed class AttendeeReadModel(RegistrationsDbContext db) : IAttendeeReadModel
{
    // The tenant's query filter and row-level security apply to the query; it reads no column, so it unprotects nothing.
    public async ValueTask<bool> ExistsAsync(AttendeeId id, CancellationToken ct) =>
        await db.Attendees.AnyAsync(attendee => attendee.Id == id.Value, ct).ConfigureAwait(false);

    public async ValueTask<GetAttendeeResponse?> GetAsync(AttendeeId id, CancellationToken ct)
    {
        var row = await db.Attendees.AsNoTracking()
            .Where(attendee => attendee.Id == id.Value)
            .Select(attendee => new AttendeeRow(
                attendee.Id, attendee.EmailProtected, attendee.GivenNameProtected, attendee.FamilyName, attendee.DietaryNoteProtected))
            .FirstOrDefaultUnprotectedAsync(ct)
            .ConfigureAwait(false);
        return row is null ? null : new GetAttendeeResponse(id, row.Email, row.GivenName, row.FamilyName, row.DietaryNote);
    }

    public async ValueTask<IReadOnlyList<AttendeeResponse>> ListAsync(int offset, int limit, CancellationToken ct)
    {
        // The family name is stored in clear, so the store sorts and pages by it; the list leaves the dietary note out.
        var rows = await db.Attendees.AsNoTracking()
            .OrderBy(attendee => attendee.FamilyName)
            .ThenBy(attendee => attendee.Id)
            .Skip(offset)
            .Take(limit)
            .Select(attendee => new AttendeeListRow(attendee.Id, attendee.EmailProtected, attendee.GivenNameProtected, attendee.FamilyName))
            .ToUnprotectedListAsync(ct)
            .ConfigureAwait(false);
        return [.. rows.Select(row => new AttendeeResponse(AttendeeId.From(row.Id), row.Email, row.GivenName, row.FamilyName))];
    }

    // An attendee as the store reads it: the protected members hold their clear values once the helper has read them.
    private sealed record AttendeeRow(
        Guid Id,
        [property: Protected] string? Email,
        [property: Protected] string? GivenName,
        string FamilyName,
        [property: Protected] string? DietaryNote);

    // An attendee of the list, without the dietary note.
    private sealed record AttendeeListRow(Guid Id, [property: Protected] string? Email, [property: Protected] string? GivenName, string FamilyName);
}
