using YAF.Core.Ids;

namespace Persistence.EfCore.Tests.Conventions;

// Used only through ShelvedData's closed form, which the test assembly does not declare: like a base class in another assembly.
[TypedId]
internal readonly partial record struct ShelfId;
