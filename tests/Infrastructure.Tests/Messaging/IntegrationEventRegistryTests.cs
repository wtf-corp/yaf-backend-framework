using Microsoft.Extensions.Configuration;
using YAF.Application.Messaging;
using YAF.Application.Registration;
using YAF.Core.Classification;
using YAF.Core.Messaging;
using YAF.Core.Results;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 06 §2 (wire name), §4 (consumer names), §5 (secret members refused, deviation 15); plan 0027, T13.
public sealed class IntegrationEventRegistryTests
{
    [Fact]
    public void Register_FindsATypeByItsWireName()
    {
        var registry = new IntegrationEventRegistry();

        registry.Register(new HallOpenedV1(120).GetType());

        registry.TryFind("tests.hall-opened.v1", out var found).Should().BeTrue();
        found!.Type.Should().Be<HallOpenedV1>();
    }

    [Fact]
    public void TwoTypesWithOneWireName_FailNamingBoth()
    {
        var registry = new IntegrationEventRegistry();
        registry.Register(new HallOpenedV1(120).GetType());

        var register = () => registry.Register(new HallReopenedV1(120).GetType());

        register.Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Contain(nameof(HallOpenedV1)).And.Contain(nameof(HallReopenedV1)).And.Contain("tests.hall-opened.v1");
    }

    [Fact]
    public void TypeWithoutTheAttribute_Fails()
    {
        var register = () => new IntegrationEventRegistry().Register(new HallClosed(120).GetType());

        register.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain(nameof(HallClosed)).And.Contain("[IntegrationEvent");
    }

    // AddYafMessaging registers the event types while the host is built, so this failure stops the start.
    [Fact]
    public void TypeWithASecretMember_FailsTheStart()
    {
        var register = () => new IntegrationEventRegistry().Register(new HallLockedV1("0000").GetType());

        register.Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Contain(nameof(HallLockedV1)).And.Contain(nameof(HallLockedV1.DoorCode)).And.Contain("[SecretData]");
    }

    [Fact]
    public void TypeWithAPersonalMember_IsClassified()
    {
        var registry = new IntegrationEventRegistry();

        var personal = registry.Register(new SpeakerBookedV1(SyntheticData.Email(1)).GetType());
        var plain = registry.Register(new HallOpenedV1(120).GetType());

        (personal.IsClassified, plain.IsClassified).Should().Be((true, false));
    }

    [Fact]
    public void OnParked_FromConfiguration_OverridesTheAttribute()
    {
        var entry = new IntegrationEventRegistry().Register(new SpeakerBookedV1(SyntheticData.Email(1)).GetType());
        var configured = new OutboxOptions();
        new ConfigurationBuilder().AddInMemoryCollection([KeyValuePair.Create("Outbox:OnParked:tests.speaker-booked.v1", (string?)"Block")])
            .Build().GetSection("Outbox").Bind(configured);

        (entry.OnParkedWith(new OutboxOptions()), entry.OnParkedWith(configured)).Should().Be((OnParked.SkipAndContinue, OnParked.Block));
    }

    [Fact]
    public void TwoHandlersWithOneConsumerName_FailNamingBoth()
    {
        var registry = new IntegrationEventRegistry();
        registry.AddHandler(HallWatch(new WatchHall()));

        var add = () => registry.AddHandler(HallWatch(new CountHall()));

        add.Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Contain(nameof(WatchHall)).And.Contain(nameof(CountHall)).And.Contain("tests.hall-watch");
    }

    // The tests create each fixture once, so that the analyzers see it used (CA1812).
    private static IntegrationEventHandlerRegistration HallWatch<THandler>(THandler handler)
        where THandler : class, IIntegrationEventHandler<HallOpenedV1>
    {
        ArgumentNullException.ThrowIfNull(handler);
        return IntegrationEventHandlerRegistration.Create<HallOpenedV1, THandler>("tests.hall-watch");
    }

    [IntegrationEvent("tests.hall-opened", 1)]
    internal sealed record HallOpenedV1(int Seats) : IIntegrationEvent;

    [IntegrationEvent("tests.hall-opened", 1)]
    internal sealed record HallReopenedV1(int Seats) : IIntegrationEvent;

    internal sealed record HallClosed(int Seats) : IIntegrationEvent;

    [IntegrationEvent("tests.hall-locked", 1)]
    internal sealed record HallLockedV1([property: SecretData] string DoorCode) : IIntegrationEvent;

    [IntegrationEvent("tests.speaker-booked", 1, OnParked = OnParked.SkipAndContinue)]
    internal sealed record SpeakerBookedV1([property: PersonalData(PersonalDataCategory.Contact)] string Email) : IIntegrationEvent;

    internal sealed class WatchHall : IIntegrationEventHandler<HallOpenedV1>
    {
        public ValueTask<Result> HandleAsync(HallOpenedV1 e, MessageContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
    }

    internal sealed class CountHall : IIntegrationEventHandler<HallOpenedV1>
    {
        public ValueTask<Result> HandleAsync(HallOpenedV1 e, MessageContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());
    }
}
