using IntegrationTestApp.Notes;
using YAF.Persistence.EfCore;

namespace IntegrationTestApp;

// The table of the aggregate Note; the generator emits its members. StoreNoteHandler and the tests also add rows directly.
[MementoData]
internal sealed partial class NoteData : Note.IMemento;
