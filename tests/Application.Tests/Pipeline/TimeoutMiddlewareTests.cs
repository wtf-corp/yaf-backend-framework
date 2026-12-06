using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Pipeline;
using YAF.Core.Results;
using YAF.Testing;

namespace Application.Tests.Pipeline;

public sealed class TimeoutMiddlewareTests
{
    [Fact]
    public async Task MarkedRequest_SlowerThanItsSeconds_FailsWithRequestTimeout()
    {
        var clock = new TestClock();
        var middleware = Middleware<SlowCommand>(clock, defaultTimeout: null);

        var pending = middleware.InvokeAsync(new SlowCommand(), WaitForCancellation, TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromSeconds(4));
        pending.IsCompleted.Should().BeFalse();
        clock.Advance(TimeSpan.FromSeconds(1));
        var result = await pending.ConfigureAwait(true);

        var error = result.Errors.Should().ContainSingle().Subject;
        error.Code.Should().Be("core.request.timeout");
        error.Kind.Should().Be(ErrorKind.Unavailable);
    }

    [Fact]
    public async Task UnmarkedRequest_NoDefault_HasNoLimit()
    {
        var clock = new TestClock();
        var middleware = Middleware<PlainCommand>(clock, defaultTimeout: null);
        var seen = CancellationToken.None;

        var result = await middleware.InvokeAsync(new PlainCommand(), token =>
        {
            seen = token;
            clock.Advance(TimeSpan.FromDays(1));
            return ValueTask.FromResult(Result.Success());
        }, TestContext.Current.CancellationToken);

        result.IsSuccess.Should().BeTrue();
        seen.IsCancellationRequested.Should().BeFalse();
    }

    [Fact]
    public async Task UnmarkedRequest_DefaultSet_UsesIt()
    {
        var clock = new TestClock();
        var middleware = Middleware<PlainCommand>(clock, defaultTimeout: TimeSpan.FromSeconds(30));

        var pending = middleware.InvokeAsync(new PlainCommand(), WaitForCancellation, TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromSeconds(29));
        pending.IsCompleted.Should().BeFalse();
        clock.Advance(TimeSpan.FromSeconds(1));
        var result = await pending.ConfigureAwait(true);

        result.Errors.Should().ContainSingle().Which.Code.Should().Be("core.request.timeout");
    }

    [Fact]
    public async Task MarkedRequest_DefaultSet_UsesItsOwnSeconds()
    {
        var clock = new TestClock();
        var middleware = Middleware<SlowCommand>(clock, defaultTimeout: TimeSpan.FromMinutes(1));

        var pending = middleware.InvokeAsync(new SlowCommand(), WaitForCancellation, TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromSeconds(5));
        var result = await pending.ConfigureAwait(true);

        result.Errors.Should().ContainSingle().Which.Code.Should().Be("core.request.timeout");
    }

    [Fact]
    public async Task MarkedRequest_FasterThanItsSeconds_ReturnsTheResult()
    {
        var clock = new TestClock();
        var middleware = Middleware<SlowCommand>(clock, defaultTimeout: null);

        var result = await middleware.InvokeAsync(
            new SlowCommand(), _ => ValueTask.FromResult(Result.Success()), TestContext.Current.CancellationToken);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task CallerCancels_IsNotATimeout()
    {
        var clock = new TestClock();
        var middleware = Middleware<SlowCommand>(clock, defaultTimeout: null);
        using var caller = new CancellationTokenSource();

        var pending = middleware.InvokeAsync(new SlowCommand(), WaitForCancellation, caller.Token);
        await caller.CancelAsync();
        var act = () => pending.AsTask();

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void Attribute_SecondsNotPositive_Throws()
    {
        var act = () => new TimeoutAttribute(0);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Attribute_SecondsAboveTheTimerLimit_Throws()
    {
        var act = () => new TimeoutAttribute(4_294_968);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Attribute_TheTimerLimit_IsAccepted()
    {
        new TimeoutAttribute(4_294_967).Seconds.Should().Be(4_294_967);
    }

    private static TimeoutMiddleware<TRequest, Result> Middleware<TRequest>(TestClock clock, TimeSpan? defaultTimeout)
        where TRequest : IRequest<Result> =>
        new(clock.TimeProvider, Options.Create(new PipelineOptions { DefaultTimeout = defaultTimeout }));

    private static async ValueTask<Result> WaitForCancellation(CancellationToken ct)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
        return Result.Success();
    }

    [Timeout(5)]
    private sealed record SlowCommand : ICommand<Result>;

    private sealed record PlainCommand : ICommand<Result>;
}
