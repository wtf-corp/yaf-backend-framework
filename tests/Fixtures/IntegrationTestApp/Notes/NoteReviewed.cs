using YAF.Core.Messaging;

namespace IntegrationTestApp.Notes;

// The integration event of a review of an archived note, under the app's own name like NoteAdded. It carries only the note's id.
[IntegrationEvent("testapp.notes.note-reviewed", 1)]
internal sealed record NoteReviewed(Guid NoteId) : IIntegrationEvent;
