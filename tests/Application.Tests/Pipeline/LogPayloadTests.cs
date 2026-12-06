using Microsoft.Extensions.Logging;
using YAF.Application;
using YAF.Application.Pipeline;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Testing;

namespace Application.Tests.Pipeline;

/// <summary>A command marked <see cref="LogPayloadAttribute"/>.</summary>
[LogPayload]
internal sealed record RenameRoomCommand(string NewName) : ICommand<Result>;

public sealed class LogPayloadTests : IDisposable
{
    private const string SecretName = "Ada Example";

    private readonly TelemetryCapture _capture = new();
    private readonly YafActivity _yafActivity = new(new ErasingRedactorProvider());
    private readonly RecordingFormatter _formatter = new();

    [Fact]
    public async Task MarkedRequest_IsLoggedThroughTheFormatter()
    {
        var log = new RecordingLogger<TelemetryMiddleware<RenameRoomCommand, Result>>();
        var command = new RenameRoomCommand(SecretName);

        await new TelemetryMiddleware<RenameRoomCommand, Result>(log, _capture, _yafActivity, Accessor(), _formatter)
            .InvokeAsync(command, _ => ValueTask.FromResult(Result.Success()), TestContext.Current.CancellationToken);

        _formatter.Formatted.Should().ContainSingle().Which.Should().BeSameAs(command);
        var payload = log.Records.Should().ContainSingle(record => record.Id.Id == 1004).Subject;
        payload.Id.Name.Should().Be("Payload");
        payload.Level.Should().Be(LogLevel.Debug);
        payload.State.Should().Contain(new KeyValuePair<string, object?>("Payload", RecordingFormatter.Redacted));
        log.Records.Should().NotContain(record => record.Message.Contains(SecretName, StringComparison.Ordinal)
            || record.State.Any(value => (value.Value as string ?? string.Empty).Contains(SecretName, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task UnmarkedRequest_IsNotLogged()
    {
        var log = new RecordingLogger<TelemetryMiddleware<RenameSpeakerCommand, Result>>();

        await new TelemetryMiddleware<RenameSpeakerCommand, Result>(log, _capture, _yafActivity, Accessor(), _formatter)
            .InvokeAsync(new RenameSpeakerCommand(SecretName), _ => ValueTask.FromResult(Result.Success()), TestContext.Current.CancellationToken);

        _formatter.Formatted.Should().BeEmpty();
        log.Records.Select(record => record.Id.Id).Should().Equal(1001, 1002);
    }

    [Fact]
    public async Task NoFormatter_LogsNothing()
    {
        var log = new RecordingLogger<TelemetryMiddleware<RenameRoomCommand, Result>>();

        await new TelemetryMiddleware<RenameRoomCommand, Result>(log, _capture, _yafActivity, Accessor())
            .InvokeAsync(new RenameRoomCommand(SecretName), _ => ValueTask.FromResult(Result.Success()), TestContext.Current.CancellationToken);

        log.Records.Select(record => record.Id.Id).Should().Equal(1001, 1002);
    }

    public void Dispose() => _capture.Dispose();

    private static FakeExecutionContext Accessor() => FakeExecutionContext.ForUser(UserId.New(), TenantId.New());

    private sealed class RecordingFormatter : IRedactingFormatter
    {
        public const string Redacted = "{\"NewName\":\"[redacted]\"}";

        public List<object> Formatted { get; } = [];

        public string Format(object value)
        {
            Formatted.Add(value);
            return Redacted;
        }
    }
}
