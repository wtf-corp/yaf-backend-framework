using System.Text.Json.Serialization;
using IntegrationTestApp.Notes;
using YAF.Application.Jobs;

namespace IntegrationTestApp.Jobs;

// The job of the test app: stores a note later, in the tenant that scheduled it.
[Job("testapp.store-note-later")]
internal sealed record StoreNoteLater(NoteId NoteId) : IJob;

// The serializer metadata of the app's jobs, which the scheduler and the runner read from the job type's assembly (07 §1).
[JsonSerializable(typeof(StoreNoteLater))]
internal sealed partial class TestAppJobsContext : JsonSerializerContext;
