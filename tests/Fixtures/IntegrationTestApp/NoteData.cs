using YAF.Persistence.EfCore;

namespace IntegrationTestApp;

// The one table of the test app; the migration creates it.
internal sealed class NoteData : AggregateData;
