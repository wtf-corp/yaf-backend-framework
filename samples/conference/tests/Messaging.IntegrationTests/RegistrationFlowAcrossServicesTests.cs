using YAF.Core.Ids;
using YAF.Testing.Integration;

namespace YAF.Samples.Conference.Messaging.IntegrationTests;

// The registration flow across both services (18 §2 row M8 exit; 16 §1.1, §5), on the transport CONFERENCE_TEST_TRANSPORT names: a session
// published through Catalog's API, an attendee and a registration submitted through Registrations' API. Registrations' process asks Catalog
// for a seat, Catalog answers, and the process settles the registration. The timeout is proved in RegistrationTimeoutAcrossServicesTests.
[Trait("Category", "Docker")]
public sealed class RegistrationFlowAcrossServicesTests : IClassFixture<YafRabbitMqFixture>, IAsyncLifetime
{
    private const string SeatLimitExceeded = "catalog.session.seat_limit_exceeded";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TwoServices _services;
    private readonly TenantId _tenant;
    private RegistrationFlow _flow = null!;

    public RegistrationFlowAcrossServicesTests(YafRabbitMqFixture rabbit)
    {
        _services = new TwoServices(rabbit);
        _tenant = _services.Catalog.NewTenant();
    }

    public async ValueTask InitializeAsync()
    {
        await _services.StartAsync().ConfigureAwait(true);
        _flow = new RegistrationFlow(_services, _tenant);
    }

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    [Fact]
    public async Task SubmittedRegistration_IsConfirmedAndTakesASeatAsync()
    {
        var session = await _flow.PublishSessionAsync(capacity: 2, _ct).ConfigureAwait(true);

        var registration = await _flow.SubmitAsync(session, _ct).ConfigureAwait(true);

        await _flow.WaitForAsync(registration, "Confirmed -", _ct).ConfigureAwait(true);
        (await _flow.SeatsAsync(session, _ct).ConfigureAwait(true)).Should().Be(1);
    }

    // The first registration takes the only seat; the second is rejected with Catalog's error code as its reason.
    [Fact]
    public async Task RegistrationForAFullSession_IsRejectedAsync()
    {
        var session = await _flow.PublishSessionAsync(capacity: 1, _ct).ConfigureAwait(true);
        var first = await _flow.SubmitAsync(session, _ct).ConfigureAwait(true);
        await _flow.WaitForAsync(first, "Confirmed -", _ct).ConfigureAwait(true);

        var second = await _flow.SubmitAsync(session, _ct).ConfigureAwait(true);

        await _flow.WaitForAsync(second, $"Rejected {SeatLimitExceeded}", _ct).ConfigureAwait(true);
        (await _flow.SeatsAsync(session, _ct).ConfigureAwait(true)).Should().Be(1);
    }
}
