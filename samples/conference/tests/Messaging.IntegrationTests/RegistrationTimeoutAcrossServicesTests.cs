using YAF.Application.Telemetry;
using YAF.Core.Ids;

namespace YAF.Samples.Conference.Messaging.IntegrationTests;

// A registration whose seat request gets no answer in 10 minutes, across both services (18 §2 row M8 exit; 16 §1.1; 04 §9; plan 0033,
// deviation 5): Registrations cancels it and asks Catalog to release the seat, and the answer that comes late is ignored. Always on the
// in-memory transport, whatever CONFERENCE_TEST_TRANSPORT names: the test carries the messages, so it can hold Catalog's answer back, which
// nothing allows on RabbitMQ. Registrations' clock is moved for the timeout.
[Trait("Category", "Docker")]
public sealed class RegistrationTimeoutAcrossServicesTests : IAsyncLifetime
{
    private static readonly TimeSpan s_reservationTime = TimeSpan.FromMinutes(10);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TwoServices _services = TwoServices.InMemory();
    private RegistrationFlow _flow = null!;

    public async ValueTask InitializeAsync()
    {
        await _services.StartAsync().ConfigureAwait(true);
        _flow = new RegistrationFlow(_services, _services.Catalog.NewTenant());
    }

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    // Catalog reserves the seat, but its answer is held back until the release has freed it again.
    [Fact]
    public async Task NoAnswerInTenMinutes_CancelsAndFreesTheSeatAsync()
    {
        var session = await _flow.PublishSessionAsync(capacity: 1, _ct).ConfigureAwait(true);
        var registration = await _flow.SubmitAsync(session, _ct).ConfigureAwait(true);
        (await _services.CarryToCatalogAsync(_flow.Tenant, _flow.Attendant, _ct).ConfigureAwait(true)).Should().Be(1);
        var reserved = await _flow.SeatsAsync(session, _ct).ConfigureAwait(true);

        _services.Registrations.Clock.Advance(s_reservationTime);
        await _services.Registrations.Jobs.RunDueAsync(_ct).ConfigureAwait(true);
        var released = await _services.CarryToCatalogAsync(_flow.Tenant, _flow.Attendant, _ct).ConfigureAwait(true);
        var late = await _services.CarryToRegistrationsAsync(_flow.Tenant, _flow.Attendant, _ct).ConfigureAwait(true);
        await _services.Registrations.Jobs.RunDueAsync(_ct).ConfigureAwait(true);

        reserved.Should().Be(1);
        released.Should().Be(1);
        late.Should().Be(1);
        (await _flow.RegistrationAsync(registration, _ct).ConfigureAwait(true)).Should().Be("Cancelled registrations.registration.timed_out");
        (await _flow.SeatsAsync(session, _ct).ConfigureAwait(true)).Should().Be(0);
        _services.Registrations.Logs.GetSnapshot().Should().ContainSingle(record => record.Id.Id == TelemetryCatalog.ProcessMessageIgnored);
    }
}
