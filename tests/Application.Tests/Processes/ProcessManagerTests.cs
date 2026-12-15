using System.Globalization;
using YAF.Application;
using YAF.Application.Processes;
using YAF.Core.Ids;
using YAF.Core.Results;

namespace Application.Tests.Processes;

public sealed class ProcessManagerTests
{
    private static readonly Guid s_orderId = Guid.Parse("0197a3c4-5e6f-7a8b-9c0d-1e2f3a4b5c6d");

    [Fact]
    public void Correlate_GivesTheKeyOfEachMessageType()
    {
        var process = new OrderProcess();

        var started = process.Correlation.KeyOf(new OrderPlaced(s_orderId));
        var paid = process.Correlation.KeyOf(new OrderPaid("order-0001"));

        started.Should().Be("0197a3c4-5e6f-7a8b-9c0d-1e2f3a4b5c6d");
        paid.Should().Be("order-0001");
    }

    [Fact]
    public void Correlate_TwiceForOneType_Throws()
    {
        var process = new TwiceCorrelatedProcess();

        var build = () => process.Correlation;

        build.Should().Throw<InvalidOperationException>().WithMessage($"*{typeof(OrderPlaced).FullName}*");
    }

    [Fact]
    public void KeyOf_AnUncorrelatedType_Throws()
    {
        var process = new OrderProcess();

        var keyOf = () => process.Correlation.KeyOf(new OrderShipped(s_orderId));

        keyOf.Should().Throw<InvalidOperationException>().WithMessage($"*{typeof(OrderShipped).FullName}*");
    }

    [Fact]
    public void Key_IsInvariantText()
    {
        var process = new InvariantKeyProcess();
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("sv-SE");
        string byGuid;
        string byTypedId;

        try
        {
            byGuid = process.Correlation.KeyOf(new OrderPlaced(s_orderId));
            byTypedId = process.Correlation.KeyOf(new JobQueued(JobId.From(s_orderId)));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        byGuid.Should().Be(s_orderId.ToString("D", CultureInfo.InvariantCulture));
        byTypedId.Should().Be(byGuid);
    }

    [Fact]
    public void Data_IsANewStateUntilTheRouterRestoresOne()
    {
        var process = new OrderProcess();
        var restored = new OrderProcess.State { Step = "paid" };

        var before = process.CurrentState.Step;
        process.CurrentState = restored;

        before.Should().Be("new");
        process.CurrentState.Should().BeSameAs(restored);
    }

    [Fact]
    public void MessageInterfaces_EachDeclareHandleAsyncWithTheProcessContext()
    {
        var shapes = new[] { typeof(IStartedBy<OrderPlaced>), typeof(IHandles<OrderPlaced>), typeof(IHandlesTimeout<OrderPlaced>) }
            .Select(type => type.GetMethod("HandleAsync")!)
            .Select(method => (method.ReturnType, Parameters: method.GetParameters().Select(p => p.ParameterType).ToArray()));

        shapes.Should().AllSatisfy(shape =>
        {
            shape.ReturnType.Should().Be<ValueTask<Result>>();
            shape.Parameters.Should().Equal(typeof(OrderPlaced), typeof(IProcessContext), typeof(CancellationToken));
        });
    }

    [Fact]
    public void IProcessRouter_RouteAsync_TakesTheProcessAndTheMessage()
    {
        var method = typeof(IProcessRouter).GetMethod(nameof(IProcessRouter.RouteAsync))!;

        method.ReturnType.Should().Be<ValueTask<Result>>();
        method.GetGenericArguments().Should().HaveCount(2);
        method.GetParameters().Select(p => p.ParameterType.Name).Should().Equal("TMessage", nameof(CancellationToken));
    }

    [Fact]
    public void ProcessContext_DeclaresPublishSendRequestTimeoutAndComplete() =>
        typeof(IProcessContext).GetMethods().Select(m => m.Name).Should().BeEquivalentTo(
            nameof(IProcessContext.Publish), nameof(IProcessContext.Send), nameof(IProcessContext.RequestTimeout), nameof(IProcessContext.Complete));

    [Fact]
    public void ProcessState_IsAbstract() => typeof(ProcessState).IsAbstract.Should().BeTrue();

    private sealed record OrderPlaced(Guid OrderId);

    private sealed record OrderPaid(string OrderNumber);

    private sealed record OrderShipped(Guid OrderId);

    private sealed record JobQueued(JobId JobId);

    private sealed record OrderTimedOut(Guid OrderId);

    private sealed class OrderProcess : ProcessManager<OrderProcess.State>,
        IStartedBy<OrderPlaced>, IHandles<OrderPaid>, IHandlesTimeout<OrderTimedOut>
    {
        public ValueTask<Result> HandleAsync(OrderPlaced message, IProcessContext context, CancellationToken ct)
        {
            Data.Step = "placed";
            context.RequestTimeout(new OrderTimedOut(message.OrderId), TimeSpan.FromMinutes(10));
            return ValueTask.FromResult(Result.Success());
        }

        public ValueTask<Result> HandleAsync(OrderPaid message, IProcessContext context, CancellationToken ct)
        {
            context.Complete();
            return ValueTask.FromResult(Result.Success());
        }

        public ValueTask<Result> HandleAsync(OrderTimedOut message, IProcessContext context, CancellationToken ct)
        {
            context.Complete();
            return ValueTask.FromResult(Result.Success());
        }

        protected override void Correlate(ICorrelationBuilder c) => c
            .On<OrderPlaced>(e => e.OrderId)
            .On<OrderPaid>(e => e.OrderNumber);

        internal sealed class State : ProcessState
        {
            public string Step { get; set; } = "new";
        }
    }

    private sealed class TwiceCorrelatedProcess : ProcessManager<OrderProcess.State>
    {
        protected override void Correlate(ICorrelationBuilder c) => c
            .On<OrderPlaced>(e => e.OrderId)
            .On<OrderPlaced>(e => e.OrderId);
    }

    private sealed class InvariantKeyProcess : ProcessManager<OrderProcess.State>
    {
        protected override void Correlate(ICorrelationBuilder c) => c
            .On<OrderPlaced>(e => e.OrderId)
            .On<JobQueued>(e => e.JobId);
    }
}
