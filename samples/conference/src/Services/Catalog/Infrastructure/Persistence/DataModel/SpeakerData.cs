using YAF.Persistence.EfCore;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Infrastructure.Persistence.DataModel;

/// <summary>
/// The stored state of a session's speaker. The generator emits its members from <see cref="Speaker.IMemento"/>, with the storage shape of
/// field protection for the personal members that are not stored in clear (05 §6).
/// </summary>
[MementoData]
internal sealed partial class SpeakerData : Speaker.IMemento;
