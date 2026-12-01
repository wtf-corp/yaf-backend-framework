using YAF.Application.Pipeline;
using YAF.Application.Registration;
using YAF.Core.Results;

namespace Application.Tests.Dispatching;

public sealed class MiddlewareCacheTests
{
    [Fact]
    public void StepsFor_SameRequestTypeTwice_ReturnsTheSameSteps()
    {
        var cache = new MiddlewareCache();
        PipelineStep[] steps = [new(typeof(OuterMiddleware<,>), PipelineScope.All)];

        var first = cache.StepsFor<PingCommand, Result>(steps);
        var second = cache.StepsFor<PingCommand, Result>(steps);

        second.Should().BeSameAs(first);
        first.Should().Equal(typeof(OuterMiddleware<PingCommand, Result>));
    }

    [Fact]
    public void StepsFor_CommandAndQuery_ApplyTheirScopes()
    {
        var cache = new MiddlewareCache();
        PipelineStep[] steps =
        [
            new(typeof(OuterMiddleware<,>), PipelineScope.All),
            new(typeof(InnerMiddleware<,>), PipelineScope.Commands),
            new(typeof(RefusingMiddleware<,>), PipelineScope.Queries),
            new(typeof(ShortCircuitMiddleware), PipelineScope.All),
        ];

        var command = cache.StepsFor<PingCommand, Result>(steps);
        var query = cache.StepsFor<PingQuery, Result>(steps);

        command.Should().Equal(typeof(OuterMiddleware<PingCommand, Result>), typeof(InnerMiddleware<PingCommand, Result>), typeof(ShortCircuitMiddleware));
        query.Should().Equal(typeof(OuterMiddleware<PingQuery, Result>), typeof(RefusingMiddleware<PingQuery, Result>));
    }

    [Fact]
    public void StepsFor_OtherPipeline_ReturnsItsSteps()
    {
        var cache = new MiddlewareCache();
        cache.StepsFor<PingCommand, Result>([new(typeof(OuterMiddleware<,>), PipelineScope.All)]);

        var steps = cache.StepsFor<PingCommand, Result>([new(typeof(InnerMiddleware<,>), PipelineScope.All)]);

        steps.Should().Equal(typeof(InnerMiddleware<PingCommand, Result>));
    }
}
