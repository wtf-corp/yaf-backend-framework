using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Errors;
using YAF.Application.Input;
using YAF.Application.Pipeline;
using YAF.Application.UnitOfWork;
using YAF.Core.Results;
using YAF.Testing;

namespace Application.Tests.Pipeline;

public sealed class EntryPointPipelineTests
{
    private readonly TestClock _clock = new();
    private readonly FakeUnitOfWork _unitOfWork = new();

    [Fact]
    public async Task Payload_WithAControlCharacter_FailsWithInputInvalidCharacters_AndTheWorkDoesNotRun()
    {
        var ran = false;

        var result = await Pipeline().RunAsync(new SessionChanged("a\u0001b"), typeof(PlainHandler), _ =>
        {
            ran = true;
            return ValueTask.FromResult(Result.Success());
        }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(InputErrors.InvalidCharacters);
        result.Errors.Should().ContainSingle().Which.Target.Should().Be("title");
        ran.Should().BeFalse();
        (_unitOfWork.Commits + _unitOfWork.Rollbacks).Should().Be(0);
    }

    [Fact]
    public async Task Text_SuchAsALessThanSign_ReachesTheWorkUnchanged()
    {
        var payload = new SessionChanged("a < b & c");
        string? seen = null;

        var result = await Pipeline().RunAsync(payload, typeof(PlainHandler), _ =>
        {
            seen = payload.Title;
            return ValueTask.FromResult(Result.Success());
        }, TestContext.Current.CancellationToken);

        result.ShouldSucceed();
        seen.Should().Be("a < b & c");
    }

    [Fact]
    public async Task Work_RunsInsideTheUnitOfWork()
    {
        var result = await Pipeline().RunAsync(
            new SessionChanged("Keynote"), typeof(PlainHandler), _ => ValueTask.FromResult(Result.Success()), TestContext.Current.CancellationToken);

        result.ShouldSucceed();
        _unitOfWork.Commits.Should().Be(1);
    }

    [Fact]
    public async Task FailedResult_IsReturnedAndRolledBack()
    {
        var result = await Pipeline().RunAsync(
            new SessionChanged("Keynote"),
            typeof(PlainHandler),
            _ => ValueTask.FromResult(Result.Failure(ApplicationErrors.ConcurrencyConflict.ToError())),
            TestContext.Current.CancellationToken);

        result.ShouldFailWith(ApplicationErrors.ConcurrencyConflict);
        _unitOfWork.Rollbacks.Should().Be(1);
        _unitOfWork.Commits.Should().Be(0);
    }

    [Fact]
    public async Task ConcurrencyConflict_BecomesConflict()
    {
        var result = await Pipeline().RunAsync(
            new SessionChanged("Keynote"), typeof(PlainHandler), _ => throw new ConcurrencyConflictException(), TestContext.Current.CancellationToken);

        result.ShouldFailWith(ApplicationErrors.ConcurrencyConflict);
        result.Errors.Should().ContainSingle().Which.Kind.Should().Be(ErrorKind.Conflict);
    }

    [Fact]
    public async Task DependencyUnavailable_BecomesUnavailable()
    {
        var result = await Pipeline().RunAsync(
            new SessionChanged("Keynote"), typeof(PlainHandler), _ => throw new DependencyUnavailableException("down"), TestContext.Current.CancellationToken);

        result.ShouldFailWith(ApplicationErrors.DependencyUnavailable);
        result.Errors.Should().ContainSingle().Which.Kind.Should().Be(ErrorKind.Unavailable);
    }

    [Fact]
    public async Task OtherException_IsRethrown()
    {
        var thrown = new InvalidOperationException("broken");

        var act = () => Pipeline().RunAsync(
            new SessionChanged("Keynote"), typeof(PlainHandler), _ => throw thrown, TestContext.Current.CancellationToken).AsTask();

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(thrown);
    }

    [Fact]
    public async Task Timeout_OnTheHandlerType_FailsWithCoreRequestTimeout()
    {
        var pending = Pipeline(defaultTimeout: TimeSpan.FromMinutes(1))
            .RunAsync(new SessionChanged("Keynote"), typeof(SlowHandler), WaitForCancellation, TestContext.Current.CancellationToken);
        _clock.Advance(TimeSpan.FromSeconds(4));
        pending.IsCompleted.Should().BeFalse();
        _clock.Advance(TimeSpan.FromSeconds(1));
        var result = await pending.ConfigureAwait(true);

        result.ShouldFailWith(ApplicationErrors.RequestTimeout);
        result.Errors.Should().ContainSingle().Which.Code.Should().Be("core.request.timeout");
    }

    [Fact]
    public async Task Timeout_UnmarkedHandler_UsesTheDefault()
    {
        var pending = Pipeline(defaultTimeout: TimeSpan.FromSeconds(30))
            .RunAsync(new SessionChanged("Keynote"), typeof(PlainHandler), WaitForCancellation, TestContext.Current.CancellationToken);
        _clock.Advance(TimeSpan.FromSeconds(30));
        var result = await pending.ConfigureAwait(true);

        result.ShouldFailWith(ApplicationErrors.RequestTimeout);
    }

    // A job row's timeout (07 §1, JobOptions.Timeout): shorter than the handler type's 5 seconds here.
    [Fact]
    public async Task Limit_OverridesTheHandlersTimeout()
    {
        var pending = Pipeline().RunAsync(
            new SessionChanged("Keynote"), typeof(SlowHandler), TimeSpan.FromSeconds(2), WaitForCancellation, TestContext.Current.CancellationToken);
        _clock.Advance(TimeSpan.FromSeconds(2));
        var result = await pending.ConfigureAwait(true);

        result.ShouldFailWith(ApplicationErrors.RequestTimeout);
    }

    [Fact]
    public async Task CallersCancellation_Passes()
    {
        using var caller = new CancellationTokenSource();

        var pending = Pipeline().RunAsync(new SessionChanged("Keynote"), typeof(SlowHandler), WaitForCancellation, caller.Token);
        await caller.CancelAsync();
        var act = () => pending.AsTask();

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task AddYafApplication_RegistersThePipelinePerScope()
    {
        var services = new ServiceCollection();
        services.AddYafApplication(_ => { });
        services.AddScoped<IUnitOfWork, FakeUnitOfWork>();
        await using var provider = services.BuildServiceProvider();
        await using var first = provider.CreateAsyncScope();
        await using var second = provider.CreateAsyncScope();

        var pipeline = first.ServiceProvider.GetRequiredService<EntryPointPipeline>();

        pipeline.Should().BeSameAs(first.ServiceProvider.GetRequiredService<EntryPointPipeline>());
        pipeline.Should().NotBeSameAs(second.ServiceProvider.GetRequiredService<EntryPointPipeline>());
    }

    private EntryPointPipeline Pipeline(TimeSpan? defaultTimeout = null) =>
        new(new UnitOfWorkScope(_unitOfWork), _clock.TimeProvider, Options.Create(new PipelineOptions { DefaultTimeout = defaultTimeout }));

    private static async ValueTask<Result> WaitForCancellation(CancellationToken ct)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
        return Result.Success();
    }

    private sealed record SessionChanged(string Title);

    private static class PlainHandler
    {
    }

    [Timeout(5)]
    private static class SlowHandler
    {
    }
}
