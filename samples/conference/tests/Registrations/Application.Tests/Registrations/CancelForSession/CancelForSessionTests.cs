using YAF.Application;
using YAF.Application.Jobs;
using YAF.Application.Messaging;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Samples.Conference.Registrations.Application.Registrations.CancelForSession;
using YAF.Samples.Conference.Registrations.Application.Registrations.Settle;
using YAF.Samples.Conference.Registrations.Application.Sessions.IntegrationEvents;
using YAF.Samples.Conference.Registrations.Application.Tests.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Registrations.CancelForSession;

public sealed class CancelForSessionTests
{
    private static readonly DateTimeOffset s_cancelledAt = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly InMemoryRegistrationRepository _registrations = new(new ListTracker());
    private readonly RecordingJobScheduler _scheduler = new();
    private readonly SessionId _session = SessionId.New();
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Consumer_SchedulesTheFanOutOfTheSessionOnceAsync()
    {
        var context = new MessageContext(
            MessageId.New(), "conference.catalog.session-cancelled.v2", "registrations.session-cancellation", 1, s_cancelledAt, null);

        var result = await new CancelRegistrationsOnSessionCancelled(_scheduler)
            .HandleAsync(new SessionCancelledV2(_session.Value, s_cancelledAt), context, _ct);

        result.ShouldSucceed();
        _scheduler.Scheduled().Should().Equal(
            (new CancelRegistrationsForSession(_session.Value),
                new JobOptions(DeduplicationKey: $"registrations.cancel-registrations-for-session:{_session}")));
    }

    [Fact]
    public async Task FanOut_SchedulesOneJobPerOpenRegistrationOfTheSessionAsync()
    {
        var pending = await StoreAsync(_session);
        var confirmed = await StoreAsync(_session, registration => registration.Confirm());
        await StoreAsync(_session, registration => registration.Reject("catalog.session.seat_limit_exceeded"));
        await StoreAsync(SessionId.New());

        var result = await FanOutAsync();

        result.ShouldSucceed();
        _scheduler.Scheduled().Should().BeEquivalentTo([Scheduled(pending), Scheduled(confirmed)]);
    }

    [Fact]
    public async Task FanOut_OverMoreThanOnePage_SchedulesEveryRegistrationOnceAsync()
    {
        List<RegistrationId> open = [];
        for (var i = 0; i < (2 * CancelRegistrationsForSessionHandler.PageSize) + 1; i++)
        {
            open.Add(await StoreAsync(_session));
        }

        var result = await FanOutAsync();

        result.ShouldSucceed();
        _scheduler.Scheduled().Should().Equal(open.OrderBy(id => id.Value).Select(Scheduled));
    }

    [Fact]
    public async Task FanOut_Twice_SchedulesTheSameJobsWithTheSameKeysAsync()
    {
        var pending = await StoreAsync(_session);
        await FanOutAsync();

        var result = await FanOutAsync();

        result.ShouldSucceed();
        _scheduler.Scheduled().Should().Equal(Scheduled(pending), Scheduled(pending));
    }

    [Fact]
    public async Task CancelOne_SendsCancelRegistrationWithTheReasonAsync()
    {
        var dispatcher = new FanOutDispatcher(_registrations);
        var registration = RegistrationId.New();

        var result = await new CancelRegistrationOfCancelledSessionHandler(dispatcher).HandleAsync(
            new CancelRegistrationOfCancelledSession(registration.Value), Context("registrations.cancel-registration-of-cancelled-session"), _ct);

        result.ShouldSucceed();
        dispatcher.Sent.Should().Equal(new CancelRegistrationCommand(registration, "registrations.registration.session_cancelled"));
    }

    private static JobContext Context(string name) => new(JobId.New(), name, "default", 1);

    private static (IJob, JobOptions?) Scheduled(RegistrationId registration) =>
        (new CancelRegistrationOfCancelledSession(registration.Value),
            new JobOptions(DeduplicationKey: $"registrations.cancel-registration-of-cancelled-session:{registration}"));

    private ValueTask<Result> FanOutAsync() =>
        new CancelRegistrationsForSessionHandler(new FanOutDispatcher(_registrations), _scheduler).HandleAsync(
            new CancelRegistrationsForSession(_session.Value), Context("registrations.cancel-registrations-for-session"), _ct);

    // A registration of the session, submitted and then changed as asked.
    private async Task<RegistrationId> StoreAsync(SessionId session, Func<Registration, Result>? change = null)
    {
        var registration = Registration.Submit(RegistrationId.New(), AttendeeId.New(), session).ShouldSucceed();
        change?.Invoke(registration).ShouldSucceed();
        await _registrations.AddAsync(registration, _ct).ConfigureAwait(true);
        return registration.Id;
    }

    // Answers the fan-out's query with its handler over the in-memory registrations, and records every other request, answering success.
    private sealed class FanOutDispatcher(InMemoryRegistrationRepository registrations) : IDispatcher
    {
        public List<object> Sent { get; } = [];

        public async ValueTask<TResult> SendAsync<TResult>(IRequest<TResult> request, CancellationToken ct = default)
        {
            if (request is ListOpenRegistrationsOfSessionQuery query)
            {
                return (TResult)(object)await new ListOpenRegistrationsOfSessionHandler(registrations).HandleAsync(query, ct).ConfigureAwait(true);
            }

            Sent.Add(request);
            return (TResult)(object)Result.Success();
        }

        public IAsyncEnumerable<TItem> StreamAsync<TItem>(IStreamQuery<TItem> query, CancellationToken ct = default) =>
            throw new NotSupportedException("The fan-out streams nothing.");
    }
}
