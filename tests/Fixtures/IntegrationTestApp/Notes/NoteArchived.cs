using YAF.Domain.Events;

namespace IntegrationTestApp.Notes;

internal sealed record NoteArchived(NoteId NoteId) : DomainEvent;
