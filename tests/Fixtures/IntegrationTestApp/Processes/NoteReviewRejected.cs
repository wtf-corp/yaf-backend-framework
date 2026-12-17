using YAF.Core.Messaging;

namespace IntegrationTestApp.Processes;

// The integration event of a review that refused an archived note, named like NoteReviewed. It carries only the note's id.
[IntegrationEvent("testapp.notes.note-review-rejected", 1)]
internal sealed record NoteReviewRejected(Guid NoteId) : IIntegrationEvent;
