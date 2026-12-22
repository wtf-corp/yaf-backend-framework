using YAF.Core.Ids;

namespace Infrastructure.Tests.Jobs.Fixtures;

// The typed ids of the job fixtures (ADR-0048). They are declared in the assembly of the jobs' serializer contexts, as a job's ids are: the
// System.Text.Json generator does not see what the typed-id generator adds to an id of another assembly.
[TypedId]
internal readonly partial record struct SessionId;

[TypedId]
internal readonly partial record struct HallId;
