using YAF.Persistence.EfCore;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Infrastructure.Persistence.DataModel;

/// <summary>The stored state of a session's seat. The generator emits its members from <see cref="Seat.IMemento"/> (05 §1).</summary>
[MementoData]
internal sealed partial class SeatData : Seat.IMemento;
