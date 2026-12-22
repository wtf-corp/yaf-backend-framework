using YAF.Core.Ids;

namespace Infrastructure.Tests.Jobs.Fixtures;

// The typed ids of the job fixtures (ADR-0048), declared in the assembly of the jobs' serializer contexts. The System.Text.Json generator
// does not see what the typed-id generator adds to an id of the same assembly, so the job serializer's run-time TypedIdConverterFactory
// gives these ids the converter their generated part names.
[TypedId]
internal readonly partial record struct SessionId;

[TypedId]
internal readonly partial record struct HallId;
