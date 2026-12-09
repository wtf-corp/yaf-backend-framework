using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YAF.Application;
using YAF.Application.Pipeline;
using YAF.Application.Registration;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Domain.Events;
using YAF.Testing;

namespace Application.Tests.Pipeline;

/// <summary>A command marked <see cref="LogPayloadAttribute"/>.</summary>
[LogPayload]
internal sealed record RenameRoomCommand(string NewName) : ICommand<Result>;

/// <summary>A stream query marked <see cref="LogPayloadAttribute"/>.</summary>
[LogPayload]
internal sealed record WatchRoomQuery(string NewName) : IStreamQuery<string>;

/// <summary>A stream query without the marker.</summary>
internal sealed record WatchSpeakerQuery(string NewName) : IStreamQuery<string>;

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

    [Fact]
    public async Task FormatterThrows_RequestRunsWithoutThePayloadRecord()
    {
        var log = new RecordingLogger<TelemetryMiddleware<RenameRoomCommand, Result>>();

        var result = await new TelemetryMiddleware<RenameRoomCommand, Result>(
                log, _capture, _yafActivity, Accessor(), new ThrowingFormatter(new InvalidOperationException(SecretName)))
            .InvokeAsync(new RenameRoomCommand(SecretName), _ => ValueTask.FromResult(Result.Success()), TestContext.Current.CancellationToken);

        result.IsSuccess.Should().BeTrue();
        log.Records.Select(record => record.Id.Id).Should().Equal(1001, 1002);
        log.Records.Should().NotContain(record => record.Message.Contains(SecretName, StringComparison.Ordinal)
            || record.State.Any(value => (value.Value as string ?? string.Empty).Contains(SecretName, StringComparison.Ordinal)));
        _capture.Of(nameof(RenameRoomCommand)).Should().ContainSingle().Which.GetTagItem("yaf.request.outcome").Should().Be("success");
        _capture.Durations.Should().ContainSingle().Which.Tags.Should().Contain(new KeyValuePair<string, object?>("yaf.request.outcome", "success"));
    }

    // InsufficientMemoryException derives from OutOfMemoryException, which only the runtime throws (CA2201).
    [Fact]
    public async Task FormatterOutOfMemory_ReachesTheCaller()
    {
        var middleware = new TelemetryMiddleware<RenameRoomCommand, Result>(
            new RecordingLogger<TelemetryMiddleware<RenameRoomCommand, Result>>(), _capture, _yafActivity, Accessor(),
            new ThrowingFormatter(new InsufficientMemoryException()));

        var invoke = () => middleware.InvokeAsync(
            new RenameRoomCommand(SecretName), _ => ValueTask.FromResult(Result.Success()), TestContext.Current.CancellationToken).AsTask();

        await invoke.Should().ThrowExactlyAsync<InsufficientMemoryException>().ConfigureAwait(true);
    }

    [Fact]
    public async Task MarkedStreamQuery_IsLoggedThroughTheFormatter()
    {
        var query = new WatchRoomQuery(SecretName);

        var log = await StreamAsync(query);

        _formatter.Formatted.Should().ContainSingle().Which.Should().BeSameAs(query);
        var payload = log.Should().ContainSingle(record => record.Id.Id == 1004).Subject;
        payload.State.Should().Contain(new KeyValuePair<string, object?>("RequestName", nameof(WatchRoomQuery)));
        payload.State.Should().Contain(new KeyValuePair<string, object?>("Payload", RecordingFormatter.Redacted));
        log.Should().NotContain(record => record.Message.Contains(SecretName, StringComparison.Ordinal));
    }

    [Fact]
    public async Task UnmarkedStreamQuery_IsNotLogged()
    {
        var log = await StreamAsync(new WatchSpeakerQuery(SecretName));

        _formatter.Formatted.Should().BeEmpty();
        log.Should().Contain(record => record.Id.Id == 1001);
        log.Should().NotContain(record => record.Id.Id == 1004);
    }

    public void Dispose() => _capture.Dispose();

    private static FakeExecutionContext Accessor() => FakeExecutionContext.ForUser(UserId.New(), TenantId.New());

    // Streams the query through the dispatcher, with the telemetry step alone, and returns the records of every category.
    private async Task<List<LogRecord>> StreamAsync<TQuery>(TQuery query)
        where TQuery : IStreamQuery<string>
    {
        using var logs = new RecordingLoggerProvider();
        var services = new ServiceCollection()
            .AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logs))
            .AddSingleton<IMeterFactory>(_capture)
            .AddSingleton<IRedactingFormatter>(_formatter)
            .AddYafApplication(app => app.UsePipeline(p => p.Use(typeof(TelemetryMiddleware<,>))));
        var registry = new StreamRegistry();
        registry.Register(services);
        ((ApplicationRegistrations)services.Single(service => service.ServiceType == typeof(ApplicationRegistrations)).ImplementationInstance!)
            .Add(registry);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        await scope.ServiceProvider.GetRequiredService<IDispatcher>().StreamAsync(query, TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);

        return logs.Logger.Records;
    }

    /// <summary>Hands one recording logger to every category.</summary>
    private sealed class RecordingLoggerProvider : ILoggerProvider
    {
        public RecordingLogger<RecordingLoggerProvider> Logger { get; } = new();

        public ILogger CreateLogger(string categoryName) => Logger;

        public void Dispose()
        {
        }
    }

    /// <summary>A hand-written registry for the two stream queries, each of whose handlers yields its name once.</summary>
    private sealed class StreamRegistry : IHandlerRegistry
    {
        public IReadOnlyCollection<Type> DeclaredRequests { get; } = [typeof(WatchRoomQuery), typeof(WatchSpeakerQuery)];

        public IReadOnlyCollection<Type> HandledRequests => DeclaredRequests;

        public IReadOnlyCollection<IntegrationEventHandlerRegistration> IntegrationEventHandlers { get; } = [];

        public void Register(IServiceCollection services) => services
            .AddSingleton<IStreamQueryHandler<WatchRoomQuery, string>>(new NameHandler())
            .AddSingleton<IStreamQueryHandler<WatchSpeakerQuery, string>>(new NameHandler());

        public bool TrySend<TResult>(IRequest<TResult> request, IRequestRunner runner, CancellationToken ct, out ValueTask<TResult> result)
        {
            result = default;
            return false;
        }

        public bool TryStream<TItem>(IStreamQuery<TItem> query, IRequestRunner runner, CancellationToken ct, out IAsyncEnumerable<TItem> items)
        {
            items = query switch
            {
                WatchRoomQuery room => (IAsyncEnumerable<TItem>)runner.StreamAsync<WatchRoomQuery, string>(room, ct),
                WatchSpeakerQuery speaker => (IAsyncEnumerable<TItem>)runner.StreamAsync<WatchSpeakerQuery, string>(speaker, ct),
                _ => AsyncEnumerable.Empty<TItem>(),
            };
            return query is WatchRoomQuery or WatchSpeakerQuery;
        }

        public bool TryPublish(IDomainEvent domainEvent, IRequestRunner runner, CancellationToken ct, out ValueTask<Result> result)
        {
            result = default;
            return false;
        }
    }

    private sealed class NameHandler : IStreamQueryHandler<WatchRoomQuery, string>, IStreamQueryHandler<WatchSpeakerQuery, string>
    {
        public IAsyncEnumerable<string> HandleAsync(WatchRoomQuery query, CancellationToken ct) => new[] { nameof(WatchRoomQuery) }.ToAsyncEnumerable();

        public IAsyncEnumerable<string> HandleAsync(WatchSpeakerQuery query, CancellationToken ct) => new[] { nameof(WatchSpeakerQuery) }.ToAsyncEnumerable();
    }

    private sealed class ThrowingFormatter(Exception exception) : IRedactingFormatter
    {
        public string Format(object value) => throw exception;
    }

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
