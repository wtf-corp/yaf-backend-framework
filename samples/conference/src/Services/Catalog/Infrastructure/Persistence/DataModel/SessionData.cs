using YAF.Persistence.EfCore;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Infrastructure.Persistence.DataModel;

/// <summary>The stored state of a session. The generator emits its members from <see cref="Session.IMemento"/> (05 §1).</summary>
#region data-class
[MementoData]
internal sealed partial class SessionData : Session.IMemento;
#endregion
