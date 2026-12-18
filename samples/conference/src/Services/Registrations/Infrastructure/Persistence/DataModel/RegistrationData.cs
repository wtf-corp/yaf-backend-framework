using YAF.Persistence.EfCore;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Infrastructure.Persistence.DataModel;

/// <summary>
/// The stored state of a registration. The generator emits its members from <see cref="Registration.IMemento"/>, which holds ids, a status
/// and a code and no personal data, so nothing is protected (05 §1, §6).
/// </summary>
[MementoData]
internal sealed partial class RegistrationData : Registration.IMemento;
