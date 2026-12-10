using YAF.Core.Messaging;

namespace IntegrationTestApp.Notes;

// The integration event of the test app. Its name begins with the app's Messaging:App and Messaging:Service, so the app consumes what it
// publishes.
[IntegrationEvent("testapp.notes.note-added", 1)]
internal sealed record NoteAdded(Guid NoteId) : IIntegrationEvent;
