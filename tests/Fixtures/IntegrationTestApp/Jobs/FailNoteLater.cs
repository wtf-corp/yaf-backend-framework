using System.Text.Json.Serialization;
using IntegrationTestApp.Notes;
using YAF.Application.Jobs;
using YAF.Core.Results;

namespace IntegrationTestApp.Jobs;

// The job of the test app that fails on every attempt, so that it backs off and is parked at its limit (07 §5 item 2; plan 0032, T61).
[Job("testapp.fail-note-later")]
internal sealed record FailNoteLater : IJob;

internal sealed class FailNoteLaterHandler : IJobHandler<FailNoteLater>
{
    public ValueTask<Result> HandleAsync(FailNoteLater job, JobContext context, CancellationToken ct) =>
        ValueTask.FromResult<Result>(NoteErrors.NotFound.ToError());
}

[JsonSerializable(typeof(FailNoteLater))]
internal sealed partial class FailNoteLaterJsonContext : JsonSerializerContext;
