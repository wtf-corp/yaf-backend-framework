namespace IntegrationTestApp.Processes;

// The timeout NoteReviewProcess asks for when it starts. It carries only the note's id.
internal sealed record NoteReviewTimedOut(Guid NoteId);
