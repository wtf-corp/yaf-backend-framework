using System.Text.Json.Serialization;
using IntegrationTestApp.Processes;

namespace IntegrationTestApp.Notes;

// The serializer metadata of the app's integration events, which the envelope reads from the event's assembly (06 §5).
[JsonSerializable(typeof(NoteAdded))]
[JsonSerializable(typeof(NoteReviewed))]
[JsonSerializable(typeof(NoteReviewRejected))]
internal sealed partial class NoteEventsContext : JsonSerializerContext;
