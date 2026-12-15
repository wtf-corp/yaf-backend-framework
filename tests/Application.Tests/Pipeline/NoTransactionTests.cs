using YAF.Application;
using YAF.Application.Pipeline;
using YAF.Core.Results;
using YAF.Testing;

namespace Application.Tests.Pipeline;

public sealed class NoTransactionTests
{
    private readonly FakeUnitOfWork _unitOfWork = new();
    private int _handlerCalls;

    [Fact]
    public async Task MarkedCommand_RunsWithoutAUnitOfWork()
    {
        var middleware = new UnitOfWorkMiddleware<SendReminderCommand, Result>(_unitOfWork);

        var result = await middleware.InvokeAsync(new SendReminderCommand(), Handler(Result.Success()), TestContext.Current.CancellationToken);

        result.IsSuccess.Should().BeTrue();
        _handlerCalls.Should().Be(1);
        _unitOfWork.Commits.Should().Be(0);
        _unitOfWork.Rollbacks.Should().Be(0);
    }

    [Fact]
    public async Task UnmarkedCommand_StillRunsInOne()
    {
        var middleware = new UnitOfWorkMiddleware<RenameSpeakerCommand, Result>(_unitOfWork);

        var result = await middleware.InvokeAsync(
            new RenameSpeakerCommand("Ada Example"), Handler(Result.Success()), TestContext.Current.CancellationToken);

        result.IsSuccess.Should().BeTrue();
        _handlerCalls.Should().Be(1);
        _unitOfWork.Commits.Should().Be(1);
    }

    [Fact]
    public async Task Marker_OnAQuery_ChangesNothing()
    {
        var middleware = new UnitOfWorkMiddleware<CountRemindersQuery, Result<int>>(_unitOfWork);

        var result = await middleware.InvokeAsync(
            new CountRemindersQuery(),
            _ =>
            {
                _handlerCalls++;
                return ValueTask.FromResult(Result.Success(3));
            },
            TestContext.Current.CancellationToken);

        result.Value.Should().Be(3);
        _handlerCalls.Should().Be(1);
        _unitOfWork.Commits.Should().Be(0);
        _unitOfWork.Rollbacks.Should().Be(0);
    }

    private RequestDelegate<Result> Handler(Result result) => _ =>
    {
        _handlerCalls++;
        return ValueTask.FromResult(result);
    };

    [NoTransaction]
    internal sealed record SendReminderCommand : ICommand<Result>;

    [NoTransaction]
    internal sealed record CountRemindersQuery : IQuery<Result<int>>;
}
