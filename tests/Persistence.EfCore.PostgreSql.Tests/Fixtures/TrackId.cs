using YAF.Core.Ids;

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures;

// The id of another aggregate, which a course refers to: the typed-id member of the test model.
[TypedId]
internal readonly partial record struct TrackId;
