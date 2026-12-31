using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Application.Tests.Registration;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Idempotency;
using YAF.Application.Pipeline;
using YAF.Core;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Testing;

namespace Application.Tests.Pipeline;

public sealed class IdempotencyMiddlewareTests : IDisposable
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("8d4f2a6b-1c3e-4a5f-9b7d-2e0f1a3b5c07"));
    private static readonly FakeExecutionContext s_user = FakeExecutionContext.ForUser(UserId.New(), s_tenant);
    private static readonly KeyedExecutionContext s_keyed = new(s_user, "order-7f3a");
    private static readonly DateTimeOffset s_noonInWarsaw = new(2027, 6, 1, 12, 0, 0, TimeSpan.FromHours(2));

    private readonly InMemoryIdempotencyStore _store = new();
    private readonly ServiceProvider _provider = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly MeterListener _listener = new();
    private readonly List<(string Metric, object? RequestName)> _measurements = [];
    private int _handlerCalls;

    public IdempotencyMiddlewareTests()
    {
        var factory = _provider.GetRequiredService<IMeterFactory>();
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Scope == factory && instrument.Name.StartsWith("yaf.idempotency.", StringComparison.Ordinal))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
            _measurements.Add((instrument.Name, tags.ToArray().Single(tag => tag.Key == "yaf.request.name").Value)));
        _listener.Start();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SecondRequestWithTheKey_ReturnsTheStoredResultWithoutTheHandler()
    {
        var first = await SendAsync(new BookSeatCommand("A12"));

        var second = await SendAsync(new BookSeatCommand("A12"));

        second.ShouldSucceed().Should().Be(first.ShouldSucceed());
        _handlerCalls.Should().Be(1);
    }

    [Fact]
    public async Task ADifferentPayload_IsKeyReused()
    {
        await SendAsync(new BookSeatCommand("A12"));

        (await SendAsync(new BookSeatCommand("B07"))).ShouldFailWith(IdempotencyErrors.KeyReused);
        _handlerCalls.Should().Be(1);
    }

    [Fact]
    public async Task InvokeAsync_OneInstantWithTwoOffsets_Replays()
    {
        var first = await SendAsync(new MoveSeatCommand(s_noonInWarsaw));

        var second = await SendAsync(new MoveSeatCommand(s_noonInWarsaw.ToUniversalTime()));

        second.ShouldSucceed().Should().Be(first.ShouldSucceed());
        _handlerCalls.Should().Be(1);
    }

    [Fact]
    public async Task InvokeAsync_AnotherInstant_IsKeyReused()
    {
        await SendAsync(new MoveSeatCommand(s_noonInWarsaw));

        (await SendAsync(new MoveSeatCommand(s_noonInWarsaw.AddMilliseconds(1)))).ShouldFailWith(IdempotencyErrors.KeyReused);
    }

    [Fact]
    public async Task InvokeAsync_OneInstantAsAKeyWithTwoOffsets_Replays()
    {
        await SendAsync(new PlanSeatsCommand(new Dictionary<DateTimeOffset, string> { [s_noonInWarsaw] = "A12" }));

        (await SendAsync(new PlanSeatsCommand(new Dictionary<DateTimeOffset, string> { [s_noonInWarsaw.ToUniversalTime()] = "A12" }))).ShouldSucceed();
        _handlerCalls.Should().Be(1);
    }

    [Fact]
    public async Task InvokeAsync_UnsuppliedOptionalMember_RunsAndStores()
    {
        (await SendAsync(new AnnotateSeatCommand(default))).ShouldSucceed();

        _handlerCalls.Should().Be(1);
        _store.Rows.Should().ContainSingle();
    }

    [Fact]
    public async Task InvokeAsync_SuppliedNullThenUnsupplied_IsKeyReused()
    {
        await SendAsync(new AnnotateSeatCommand((string?)null));

        (await SendAsync(new AnnotateSeatCommand(default))).ShouldFailWith(IdempotencyErrors.KeyReused);
        _handlerCalls.Should().Be(1);
    }

    [Fact]
    public async Task InvokeAsync_ResultWithoutValue_StoresNullAndReplaysASuccess()
    {
        var middleware = new IdempotencyMiddleware<ReleaseSeatCommand, Result>(s_keyed, _provider.GetRequiredService<IMeterFactory>(), _store);
        RequestDelegate<Result> handler = _ =>
        {
            _handlerCalls++;
            return ValueTask.FromResult(Result.Success());
        };
        (await middleware.InvokeAsync(new ReleaseSeatCommand("A12"), handler, Ct)).ShouldSucceed();

        var second = await middleware.InvokeAsync(new ReleaseSeatCommand("A12"), handler, Ct);

        second.ShouldSucceed();
        _handlerCalls.Should().Be(1);
        var stored = _store.Rows.Should().ContainSingle().Which.Value.Result;
        stored.Value.HasValue.Should().BeFalse();
        stored.Classification.Should().Be(YafTaxonomy.Public.Value);
    }

    // The attribute's constructor throws, so reading the result type's classification would fail the request.
    [Fact]
    public async Task InvokeAsync_WithoutTheMarker_DoesNotReadTheResultType()
    {
        var middleware = new IdempotencyMiddleware<UnmarkedCommand, Result<UnreadResult>>(s_keyed, _provider.GetRequiredService<IMeterFactory>(), _store);

        (await middleware.InvokeAsync(new UnmarkedCommand(), _ => ValueTask.FromResult(Result.Success(new UnreadResult())), Ct)).ShouldSucceed();
    }

    [Fact]
    public async Task AnotherActorWithTheKey_IsKeyReused()
    {
        await SendAsync(new BookSeatCommand("A12"));
        var other = new KeyedExecutionContext(FakeExecutionContext.ForUser(UserId.New(), s_tenant), s_keyed.IdempotencyKey);

        (await SendAsync(new BookSeatCommand("A12"), other)).ShouldFailWith(IdempotencyErrors.KeyReused);
        _handlerCalls.Should().Be(1);
    }

    [Fact]
    public async Task AKeyInProgress_IsInProgress()
    {
        _store.Held.Add((s_tenant, s_keyed.IdempotencyKey!));

        (await SendAsync(new BookSeatCommand("A12"))).ShouldFailWith(IdempotencyErrors.InProgress);
        _handlerCalls.Should().Be(0);
    }

    [Fact]
    public async Task NoKey_RunsTheHandler()
    {
        var context = new KeyedExecutionContext(s_user, key: null);
        await SendAsync(new BookSeatCommand("A12"), context);

        (await SendAsync(new BookSeatCommand("A12"), context)).ShouldSucceed();
        _handlerCalls.Should().Be(2);
        _store.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task NoTenant_IsTenantRequired()
    {
        var context = new KeyedExecutionContext(s_user.WithoutTenant(), s_keyed.IdempotencyKey);

        (await SendAsync(new BookSeatCommand("A12"), context)).ShouldFailWith(IdempotencyErrors.TenantRequired);
        _handlerCalls.Should().Be(0);
    }

    [Fact]
    public async Task AFailedResult_StoresNothing()
    {
        var failed = await Middleware<BookSeatCommand>().InvokeAsync(new BookSeatCommand("A12"), _ =>
            ValueTask.FromResult<Result<BookedSeat>>(SpeakerErrors.NotFound.ToError()), Ct);

        failed.ShouldFailWith(SpeakerErrors.NotFound);
        _store.Rows.Should().BeEmpty();
        (await SendAsync(new BookSeatCommand("A12"))).ShouldSucceed();
        _handlerCalls.Should().Be(1);
    }

    [Fact]
    public async Task ARequestWithoutTheMarker_PassesThrough()
    {
        var middleware = Middleware<PlainBookSeatCommand>();

        await middleware.InvokeAsync(new PlainBookSeatCommand("A12"), Handler("A12"), Ct);
        (await middleware.InvokeAsync(new PlainBookSeatCommand("A12"), Handler("A12"), Ct)).ShouldSucceed();

        _handlerCalls.Should().Be(2);
        _store.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task Replayed_And_Conflicts_AreCounted()
    {
        await SendAsync(new BookSeatCommand("A12"));

        await SendAsync(new BookSeatCommand("A12"));
        await SendAsync(new BookSeatCommand("B07"));

        _measurements.Should().Equal(("yaf.idempotency.replayed", nameof(BookSeatCommand)), ("yaf.idempotency.conflicts", nameof(BookSeatCommand)));
    }

    [Fact]
    public async Task IdempotentWithNoTransaction_FailsTheStart() =>
        await StartFailsAsync(typeof(UntransactedBookSeatCommand), withStore: true, $"*{typeof(UntransactedBookSeatCommand).FullName}*NoTransaction*");

    [Fact]
    public async Task IdempotentWithoutAStore_FailsTheStart() =>
        await StartFailsAsync(typeof(DeclaredBookSeatCommand), withStore: false, "*AddYafIdempotency*");

    // BuildHost registers no IKeyRing, and a classified result is stored encrypted (T9); IdempotencyProtectionTests covers the ring.
    [Fact]
    public async Task AClassifiedResultType_FailsTheStart() =>
        await StartFailsAsync(typeof(RegisterAttendeeCommand), withStore: true, $"*{typeof(RegisterAttendeeCommand).FullName}*classified*");

    [Theory]
    [InlineData(typeof(SubmitReceiptCommand))]
    [InlineData(typeof(ListAttendeesCommand))]
    [InlineData(typeof(ConfirmEmailCommand))]
    public async Task AClassifiedNestedMemberElementOrType_FailsTheStart(Type request)
    {
        ArgumentNullException.ThrowIfNull(request);

        await StartFailsAsync(request, withStore: true, $"*{request.FullName}*classified*");
    }

    // Content the serializer writes by its runtime type: the derived type's and the base interface's members are read for classification.
    [Theory]
    [InlineData(typeof(AskGuestCommand))]
    [InlineData(typeof(FindGuestCommand))]
    public async Task AClassifiedDerivedTypeOrInheritedInterfaceMember_FailsTheStart(Type request)
    {
        ArgumentNullException.ThrowIfNull(request);

        await StartFailsAsync(request, withStore: true, $"*{request.FullName}*classified*");
    }

    // Why the check reads derived types: the stored form of a Step holds the derived type's members.
    [Fact]
    public void ADerivedType_IsStoredWithItsOwnMembers() =>
        JsonSerializer.Serialize<Step>(new AskGuest("guest@example.org"), IdempotencyStartupCheck.Json).Should().Contain("\"email\"");

    [Fact]
    public async Task AnObjectResult_FailsTheStart() =>
        await StartFailsAsync(typeof(AnnotateCommand), withStore: true, $"*{typeof(AnnotateCommand).FullName}*declaration does not show*");

    [Fact]
    public async Task AMemberThatCannotBeReadBack_FailsTheStart() =>
        await StartFailsAsync(typeof(CountSeatsCommand), withStore: true, $"*{typeof(CountSeatsCommand).FullName}*cannot be read back*Count*");

    [Theory]
    [InlineData(typeof(PairSeatsCommand), "Item1")]
    [InlineData(typeof(LabelSeatCommand), "Label")]
    public async Task Start_ResultWithAPublicField_FailsNamingIt(Type request, string field)
    {
        ArgumentNullException.ThrowIfNull(request);

        await StartFailsAsync(request, withStore: true, $"*{request.FullName}*public fields*.{field}*make it a property*");
    }

    // The derived type declares no field of its own: the private field is its base type's.
    [Theory]
    [InlineData(typeof(ListItemsCommand))]
    [InlineData(typeof(ListMoreItemsCommand))]
    public async Task Start_PropertyOverAHandWrittenField_FailsNamingIt(Type request)
    {
        ArgumentNullException.ThrowIfNull(request);

        await StartFailsAsync(request, withStore: true, $"*{request.FullName}*cannot be read back*.Items*");
    }

    [Fact]
    public async Task Start_ComputedPropertyOverReplayedState_Starts() => await StartsAsync(typeof(OrderItemsCommand));

    // Why the check accepts the computed property: the state it is computed from is read back.
    [Fact]
    public void AComputedProperty_IsReadBackWithItsState()
    {
        var stored = JsonSerializer.Serialize(new ItemOrder { Items = [new Item("A12"), new Item("B07")] }, IdempotencyStartupCheck.Json);

        JsonSerializer.Deserialize<ItemOrder>(stored, IdempotencyStartupCheck.Json)!.Total.Should().Be(2);
    }

    // An enum has a public instance field, value__, and is written as a string.
    [Fact]
    public async Task Start_ResultWithAnEnumMember_Starts() => await StartsAsync(typeof(ReadSeatKindCommand));

    [Fact]
    public async Task Start_ResultWithAnIncludedField_Starts() => await StartsAsync(typeof(ReadIncludedFieldCommand));

    [Fact]
    public async Task IdempotentWithAStore_Starts() => await StartsAsync(typeof(DeclaredBookSeatCommand));

    public void Dispose()
    {
        _listener.Dispose();
        _provider.Dispose();
    }

    private static async Task StartsAsync(Type request)
    {
        using var host = BuildHost(request, withStore: true);

        await host.StartAsync(Ct).ConfigureAwait(false);
        await host.StopAsync(Ct).ConfigureAwait(false);
    }

    private static async Task StartFailsAsync(Type request, bool withStore, string message)
    {
        using var host = BuildHost(request, withStore);

        var start = () => host.StartAsync(Ct);

        (await start.Should().ThrowAsync<OptionsValidationException>().ConfigureAwait(false)).WithMessage(message);
    }

    /// <summary>A host whose one registry declares and handles <paramref name="request"/>, so that only the idempotency check can refuse it.</summary>
    private static IHost BuildHost(Type request, bool withStore)
    {
        var builder = Host.CreateEmptyApplicationBuilder(settings: null);
        if (withStore)
        {
            builder.Services.AddSingleton<IIdempotencyStore>(new InMemoryIdempotencyStore());
        }

        builder.Services.AddYafApplication(app => app.AddHandlers(typeof(IdempotencyMiddlewareTests).Assembly, new HandBuiltRegistry([request], [request])));
        return builder.Build();
    }

    private ValueTask<Result<BookedSeat>> SendAsync(BookSeatCommand command, KeyedExecutionContext? context = null) =>
        Middleware<BookSeatCommand>(context).InvokeAsync(command, Handler(command.Seat), Ct);

    private ValueTask<Result<BookedSeat>> SendAsync<TRequest>(TRequest command)
        where TRequest : IRequest<Result<BookedSeat>> =>
        Middleware<TRequest>().InvokeAsync(command, Handler("A12"), Ct);

    private IdempotencyMiddleware<TRequest, Result<BookedSeat>> Middleware<TRequest>(KeyedExecutionContext? context = null)
        where TRequest : IRequest<Result<BookedSeat>> =>
        new(context ?? s_keyed, _provider.GetRequiredService<IMeterFactory>(), _store);

    // Each run books under a new id, so that a replay is told from a second run by the value.
    private RequestDelegate<Result<BookedSeat>> Handler(string seat) => _ =>
    {
        _handlerCalls++;
        return ValueTask.FromResult(Result.Success(new BookedSeat(Guid.NewGuid(), seat)));
    };

    [Idempotent]
    internal sealed record BookSeatCommand(string Seat) : ICommand<Result<BookedSeat>>;

    internal sealed record PlainBookSeatCommand(string Seat) : ICommand<Result<BookedSeat>>;

    internal sealed record BookedSeat(Guid Id, string Seat);

    [Idempotent]
    internal sealed record MoveSeatCommand(DateTimeOffset StartsAt) : ICommand<Result<BookedSeat>>;

    [Idempotent]
    internal sealed record PlanSeatsCommand(IReadOnlyDictionary<DateTimeOffset, string> Seats) : ICommand<Result<BookedSeat>>;

    [Idempotent]
    internal sealed record AnnotateSeatCommand(Optional<string?> Note) : ICommand<Result<BookedSeat>>;

    [Idempotent]
    internal sealed record ReleaseSeatCommand(string Seat) : ICommand<Result>;

    internal sealed record UnmarkedCommand : ICommand<Result<UnreadResult>>;

    [Unreadable]
    internal sealed record UnreadResult;

    [AttributeUsage(AttributeTargets.Class)]
    private sealed class UnreadableAttribute : DataClassificationAttribute
    {
        public UnreadableAttribute()
            : base(YafTaxonomy.Public) => throw new UnreachableException();
    }

    // Only the types of the following requests are read, so they are abstract.
    [Idempotent]
    private abstract record DeclaredBookSeatCommand(string Seat) : ICommand<Result<BookedSeat>>;

    [Idempotent]
    [NoTransaction]
    private abstract record UntransactedBookSeatCommand(string Seat) : ICommand<Result<BookedSeat>>;

    [Idempotent]
    private abstract record RegisterAttendeeCommand(string Email) : ICommand<Result<RegisteredAttendee>>;

    private abstract record RegisteredAttendee(Guid Id, [property: PersonalData(PersonalDataCategory.Contact)] string Email);

    [Idempotent]
    private abstract record SubmitReceiptCommand : ICommand<Result<Receipt>>;

    [Idempotent]
    private abstract record ListAttendeesCommand : ICommand<Result<IReadOnlyList<RegisteredAttendee>>>;

    [Idempotent]
    private abstract record ConfirmEmailCommand : ICommand<Result<ContactEmail>>;

    private abstract record Receipt(Guid Id, RegisteredAttendee Attendee);

    [PersonalData(PersonalDataCategory.Contact)]
    private abstract record ContactEmail(string Value);

    [Idempotent]
    private abstract record AskGuestCommand : ICommand<Result<Step>>;

    [Idempotent]
    private abstract record FindGuestCommand : ICommand<Result<IGuest>>;

    [Idempotent]
    private abstract record AnnotateCommand : ICommand<Result<object>>;

    [Idempotent]
    private abstract record CountSeatsCommand : ICommand<Result<SeatCount>>;

    [JsonDerivedType(typeof(AskGuest), "ask")]
    private abstract record Step;

    private sealed record AskGuest([property: PersonalData(PersonalDataCategory.Contact)] string Email) : Step;

    private interface IContact
    {
        [PersonalData(PersonalDataCategory.Contact)]
        string Email { get; }
    }

    private interface IGuest : IContact;

    private abstract record SeatCount
    {
        public int Count { get; }
    }

    [Idempotent]
    private abstract record PairSeatsCommand : ICommand<Result<(int Row, string Seat)>>;

    [Idempotent]
    private abstract record LabelSeatCommand : ICommand<Result<SeatLabel>>;

    [Idempotent]
    private abstract record ListItemsCommand : ICommand<Result<ItemList>>;

    [Idempotent]
    private abstract record ListMoreItemsCommand : ICommand<Result<LongItemList>>;

    [Idempotent]
    private abstract record OrderItemsCommand : ICommand<Result<ItemOrder>>;

    [Idempotent]
    private abstract record ReadSeatKindCommand : ICommand<Result<SeatWithKind>>;

    [Idempotent]
    private abstract record ReadIncludedFieldCommand : ICommand<Result<IncludedLabel>>;

    private sealed record Item(string Seat);

    private record struct SeatLabel(string Seat)
    {
        public string Label = Seat;
    }

    private abstract record ItemList
    {
        private readonly List<Item> _items = [];

        public IReadOnlyList<Item> Items => _items;
    }

    private abstract record LongItemList : ItemList;

    private sealed record ItemOrder
    {
        public IReadOnlyList<Item> Items { get; init; } = [];

        public int Total => Items.Count;
    }

    private enum SeatKind
    {
        Standard,
        Wheelchair,
    }

    private readonly record struct SeatWithKind(SeatKind Kind);

    private record struct IncludedLabel(string Seat)
    {
        [JsonInclude]
        public string Label = Seat;
    }

    /// <summary>The rows by tenant and key; a key in <see cref="Held"/> is held by another transaction.</summary>
    private sealed class InMemoryIdempotencyStore : IIdempotencyStore
    {
        public HashSet<(TenantId, string)> Held { get; } = [];

        public Dictionary<(TenantId, string), (string RequestName, byte[] Hash, StoredIdempotencyResult Result)> Rows { get; } = [];

        public ValueTask<IdempotencyClaim> ClaimAsync(TenantId tenant, string key, string requestName, ReadOnlyMemory<byte> payloadHash, CancellationToken ct) =>
            ValueTask.FromResult(
                Held.Contains((tenant, key)) ? IdempotencyClaim.InProgress
                : !Rows.TryGetValue((tenant, key), out var row) ? IdempotencyClaim.None
                : row.RequestName == requestName && payloadHash.Span.SequenceEqual(row.Hash) ? IdempotencyClaim.Replay(row.Result)
                : IdempotencyClaim.Reused);

        public ValueTask StoreAsync(
            TenantId tenant, string key, string requestName, ReadOnlyMemory<byte> payloadHash, StoredIdempotencyResult result, CancellationToken ct)
        {
            Rows[(tenant, key)] = (requestName, payloadHash.ToArray(), result);
            return ValueTask.CompletedTask;
        }
    }
}
