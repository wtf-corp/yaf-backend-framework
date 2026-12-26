using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YAF.Application.Errors;
using YAF.Application.Pipeline;
using YAF.Application.UnitOfWork;
using YAF.Core.Results;

namespace Application.Tests.Pipeline;

public sealed class ExceptionBoundaryTests
{
    [Fact]
    public async Task Invoke_ConcurrencyConflict_FailsWithConflictCode()
    {
        var result = await InvokeAsync(_ => throw new ConcurrencyConflictException());

        var error = result.Errors.Should().ContainSingle().Subject;
        error.Code.Should().Be("core.concurrency.conflict");
        error.Kind.Should().Be(ErrorKind.Conflict);
    }

    [Fact]
    public async Task Invoke_DependencyUnavailable_FailsWithUnavailableCode()
    {
        var query = new ExceptionBoundaryMiddleware<FindSpeakerQuery, Result<string>>();

        var result = await query.InvokeAsync(
            new FindSpeakerQuery(), _ => throw new DependencyUnavailableException("down"), TestContext.Current.CancellationToken);

        var error = result.Errors.Should().ContainSingle().Subject;
        error.Code.Should().Be("core.dependency.unavailable");
        error.Kind.Should().Be(ErrorKind.Unavailable);
    }

    [Fact]
    public async Task InvalidCursorException_BecomesInvalidCursor()
    {
        var result = await InvokeAsync(_ => throw new InvalidCursorException());

        var error = result.Errors.Should().ContainSingle().Subject;
        error.Code.Should().Be("core.paging.invalid_cursor");
        error.Kind.Should().Be(ErrorKind.Validation);
    }

    [Fact]
    public void InvalidCursorException_Message_CarriesNoCursorText()
    {
        var exception = new InvalidCursorException();

        exception.Message.Should().Be("The cursor does not belong to this list.");
        ApplicationErrors.InvalidCursor.MessageTemplate.Should().NotContain("{");
    }

    [Fact]
    public async Task Invoke_Cancelled_Rethrows()
    {
        var cancelled = new OperationCanceledException();

        var act = () => InvokeAsync(_ => throw cancelled).AsTask();

        (await act.Should().ThrowAsync<OperationCanceledException>()).Which.Should().BeSameAs(cancelled);
    }

    [Fact]
    public async Task Invoke_OtherException_RethrowsWithoutLogging()
    {
        using var logs = new RecordingLoggerProvider();
        using var services = new ServiceCollection()
            .AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logs))
            .BuildServiceProvider();
        var middleware = ActivatorUtilities.CreateInstance<ExceptionBoundaryMiddleware<RenameSpeakerCommand, Result>>(services);
        var thrown = new InvalidOperationException("Ada Example");

        var act = () => middleware.InvokeAsync(
            new RenameSpeakerCommand("Ada Example"), _ => throw thrown, TestContext.Current.CancellationToken).AsTask();

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(thrown);
        logs.Logger.Records.Should().BeEmpty();
    }

    [Fact]
    public async Task Invoke_Success_ReturnsTheResultUnchanged()
    {
        var result = await InvokeAsync(_ => ValueTask.FromResult(Result.Success()));

        result.IsSuccess.Should().BeTrue();
    }

    private static ValueTask<Result> InvokeAsync(RequestDelegate<Result> next) =>
        new ExceptionBoundaryMiddleware<RenameSpeakerCommand, Result>()
            .InvokeAsync(new RenameSpeakerCommand("Ada Example"), next, TestContext.Current.CancellationToken);

    /// <summary>Hands one recording logger to every category, so that a test sees any log the middleware writes.</summary>
    private sealed class RecordingLoggerProvider : ILoggerProvider
    {
        public RecordingLogger<RecordingLoggerProvider> Logger { get; } = new();

        public ILogger CreateLogger(string categoryName) => Logger;

        public void Dispose()
        {
        }
    }
}
