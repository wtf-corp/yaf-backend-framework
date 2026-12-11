using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Infrastructure.Tests.Messaging.Fixtures;
using Microsoft.Extensions.Options;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Envelopes;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 06 §5 (the envelope, its serialization), §8 (golden file); 04 §7 (tenant, initiator, correlation and trace on every message); plan 0027, T14.
public sealed class EnvelopeSerializerTests
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000001"));
    private static readonly UserId s_user = UserId.From(Guid.Parse("0192aa00-0000-7000-8000-000000000002"));
    private static readonly MessageId s_id = MessageId.From(Guid.Parse("0193b2c4-1111-7000-8000-000000000003"));
    private static readonly JsonSerializerOptions s_indented = new() { WriteIndented = true };
    private static readonly RoomBookedV1 s_event = new("Hall A", 120, RoomKind.Workshop, new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));

    private readonly IntegrationEventRegistry _registry = new();
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 11, 18, 11, 15, 30, 123, TimeSpan.FromHours(1)).AddTicks(4567));

    public EnvelopeSerializerTests()
    {
        _registry.Register(typeof(RoomBookedV1));
        _registry.Register(typeof(SeatTakenV1));
    }

    [Fact]
    public void Write_MatchesTheGoldenFile()
    {
        var envelope = new Envelope(s_id, "urn:yaf:conference:catalog", "tests.room-booked.v1", new DateTimeOffset(2026, 11, 18, 10, 15, 30, 123, TimeSpan.Zero),
            s_tenant, CorrelationId.From(Guid.Parse("0193b2c4-2222-7000-8000-000000000004")), s_event)
        {
            Subject = "hall-a",
            TraceParent = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
            TraceState = "yaf=1",
            Initiator = new PrincipalRef(PrincipalKind.User, s_user),
            PartitionKey = "hall-a",
        };

        Approvals.Verify(Indented(Serializer().Write(envelope)), "envelope");
    }

    [Fact]
    public void Write_SystemStartedOperation_HasNoInitiator()
    {
        var json = Write(FakeExecutionContext.ForSystem("cron:rooms", s_tenant));

        json.ContainsKey("yafinitiator").Should().BeFalse();
    }

    [Fact]
    public void Write_UserStartedOperation_HasTheInitiatorKindAndId()
    {
        var json = Write(FakeExecutionContext.ForUser(s_user, s_tenant));

        json["yafinitiator"]!.GetValue<string>().Should().Be($"user:{s_user}");
    }

    [Fact]
    public void Write_TakesTenantCorrelationAndTraceFromTheContext()
    {
        using var activity = new Activity("tests.publish");
        activity.Start();
        activity.TraceStateString = "yaf=1";
        var context = FakeExecutionContext.ForUser(s_user, s_tenant);

        var json = Write(context, "hall-a");

        (json["yaftenant"]!.GetValue<string>(), json["yafcorrelation"]!.GetValue<string>(), json["yafpartition"]!.GetValue<string>())
            .Should().Be((s_tenant.ToString(), context.CorrelationId.ToString(), "hall-a"));
        (json["traceparent"]!.GetValue<string>(), json["tracestate"]!.GetValue<string>()).Should().Be((activity.Id!, "yaf=1"));
        json["source"]!.GetValue<string>().Should().Be("urn:yaf:conference:catalog");
    }

    [Fact]
    public void Write_WithoutATenant_Throws()
    {
        var write = () => Write(FakeExecutionContext.ForSystem("cron:rooms", s_tenant).WithoutTenant());

        write.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("tests.room-booked.v1").And.Contain("tenant");
    }

    [Fact]
    public void Read_UnknownMember_IsIgnored()
    {
        var json = Write(FakeExecutionContext.ForUser(s_user, s_tenant));
        json["yafunknown"] = "later";
        json["data"]!["floor"] = 3;

        Read(json, out var envelope, out _).Should().BeTrue();

        envelope!.Data.Should().Be(s_event);
    }

    [Fact]
    public void Read_MissingRequiredMember_Fails()
    {
        var json = Write(FakeExecutionContext.ForUser(s_user, s_tenant));
        json["data"]!.AsObject().Remove("seats");

        Read(json, out _, out var error).Should().BeFalse();

        error.Should().Be("The data of tests.room-booked.v1 does not bind.", "a JSON path holds keys of the body (plan 0029, T4)");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Read_MissingOrNullRequiredStringMember_Fails(bool asNull)
    {
        var json = Write(FakeExecutionContext.ForUser(s_user, s_tenant));
        var data = json["data"]!.AsObject();
        _ = asNull ? data.Remove("room") && data.TryAdd("room", null) : data.Remove("room");

        Read(json, out _, out var error).Should().BeFalse();

        error.Should().Contain("tests.room-booked.v1");
    }

    [Fact]
    public void Read_NotJson_Fails()
    {
        Serializer().TryRead("not json"u8, out _, out var error).Should().BeFalse();

        error.Should().Contain("not JSON");
    }

    [Fact]
    public void RoundTrip_KeepsEveryAttribute()
    {
        using var activity = new Activity("tests.publish");
        activity.Start();
        activity.TraceStateString = "yaf=1";
        var original = Factory().Create(s_event, s_id, FakeExecutionContext.ForSystem("consumer:rooms", s_tenant, s_user), "hall-a") with { Subject = "hall-a" };

        Serializer().TryRead(Serializer().Write(original), out var read, out _).Should().BeTrue();

        read.Should().Be(original);
    }

    [Fact]
    public void Time_IsUtcWithMilliseconds()
    {
        var json = Write(FakeExecutionContext.ForUser(s_user, s_tenant));

        (json["time"]!.GetValue<string>(), json["data"]!["startsAt"]!.GetValue<string>())
            .Should().Be(("2026-11-18T10:15:30.123Z", "2026-12-11T09:00:00.000Z"));
    }

    [Fact]
    public void Enum_IsAString()
    {
        var json = Write(FakeExecutionContext.ForUser(s_user, s_tenant));

        json["data"]!["kind"]!.GetValue<string>().Should().Be("Workshop");
    }

    [Fact]
    public void TypedId_IsTheGuidAsAString()
    {
        var (seat, previous, neighbour) = (SeatId.New(), SeatId.New(), SeatId.New());

        var data = WriteSeat(new SeatTakenV1(seat, previous, [neighbour]))["data"]!;

        data.ToJsonString().Should().Be($$"""{"seat":"{{seat.Value}}","previous":"{{previous.Value}}","neighbours":["{{neighbour.Value}}"]}""");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TypedId_RoundTrips(bool withPrevious)
    {
        var original = new SeatTakenV1(SeatId.New(), withPrevious ? SeatId.New() : null, [SeatId.New(), SeatId.New()]);

        Read(WriteSeat(original), out var envelope, out _).Should().BeTrue();

        var read = envelope!.Data.Should().BeOfType<SeatTakenV1>().Subject;
        (read.Seat, read.Previous).Should().Be((original.Seat, original.Previous));
        read.Neighbours.Should().Equal(original.Neighbours);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"not a guid\"")]
    [InlineData("{}")]
    [InlineData("missing")]
    public void Read_InvalidOrMissingTypedId_Fails(string seat)
    {
        var json = WriteSeat(new SeatTakenV1(SeatId.New(), null, []));
        var data = json["data"]!.AsObject();
        data.Remove("seat");
        if (seat != "missing")
        {
            data.Add("seat", JsonNode.Parse(seat));
        }

        Read(json, out _, out var error).Should().BeFalse();

        error.Should().Contain("tests.seat-taken.v1");
    }

    private EnvelopeSerializer Serializer() => new(_registry);

    private EnvelopeFactory Factory() =>
        new(_registry, Options.Create(new MessagingOptions { App = "conference", Service = "catalog" }), _clock.TimeProvider);

    private JsonObject Write(IExecutionContext context, string? partitionKey = null) =>
        JsonNode.Parse(Serializer().Write(Factory().Create(s_event, s_id, context, partitionKey)))!.AsObject();

    private JsonObject WriteSeat(SeatTakenV1 seatTaken) =>
        JsonNode.Parse(Serializer().Write(Factory().Create(seatTaken, s_id, FakeExecutionContext.ForUser(s_user, s_tenant), null)))!.AsObject();

    private bool Read(JsonObject json, out Envelope? envelope, out string? error) =>
        Serializer().TryRead(Encoding.UTF8.GetBytes(json.ToJsonString()), out envelope, out error);

    // The envelope is written on one line; the golden file holds it indented, member by member, in the order written.
    private static string Indented(byte[] json) => JsonNode.Parse(json)!.ToJsonString(s_indented);
}
