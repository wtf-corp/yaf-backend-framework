using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Messaging;
using YAF.Application.Registration;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Core.Results;

namespace Application.Tests.Registration;

public sealed class IntegrationEventHandlerRegistrationTests
{
    [Fact]
    public async Task InvokeAsync_WrongEventType_Throws()
    {
        var registration = IntegrationEventHandlerRegistration.Create<SeatReserved, ReserveSeat>("registrations.reserve-seat");
        await using var provider = Provider();

        var invoke = async () => await registration.InvokeAsync(provider, new SeatReleased(), Context(registration), TestContext.Current.CancellationToken)
            .ConfigureAwait(true);

        (await invoke.Should().ThrowAsync<ArgumentException>().ConfigureAwait(true)).Which.ParamName.Should().Be("integrationEvent");
    }

    [Fact]
    public async Task InvokeAsync_ItsEventType_RunsTheHandler()
    {
        var registration = IntegrationEventHandlerRegistration.Create<SeatReserved, ReserveSeat>("registrations.reserve-seat");
        await using var provider = Provider();

        var result = await registration.InvokeAsync(provider, new SeatReserved(), Context(registration), TestContext.Current.CancellationToken)
            .ConfigureAwait(true);

        result.IsSuccess.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Create_BlankConsumer_Throws(string consumer)
    {
        var create = () => IntegrationEventHandlerRegistration.Create<SeatReserved, ReserveSeat>(consumer);

        create.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("consumer");
    }

    private static ServiceProvider Provider() => new ServiceCollection().AddScoped(_ => new ReserveSeat()).BuildServiceProvider();

    private static MessageContext Context(IntegrationEventHandlerRegistration registration) =>
        new(MessageId.New(), "registrations.seat-reserved.v1", registration.Consumer, 1, DateTimeOffset.UnixEpoch, null);

    [IntegrationEvent("registrations.seat-reserved", 1)]
    internal sealed record SeatReserved : IIntegrationEvent;

    [IntegrationEvent("registrations.seat-released", 1)]
    internal sealed record SeatReleased : IIntegrationEvent;

    internal sealed class ReserveSeat : IIntegrationEventHandler<SeatReserved>
    {
        public ValueTask<Result> HandleAsync(SeatReserved e, MessageContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
    }
}
