using YAF.Persistence.EfCore;

namespace Persistence.EfCore.Tests.Repositories;

[MementoData]
internal sealed partial class NoteData : Note.IMemento;
