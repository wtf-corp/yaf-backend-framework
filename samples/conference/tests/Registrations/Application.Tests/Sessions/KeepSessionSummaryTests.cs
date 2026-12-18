using YAF.Application;
using YAF.Application.Messaging;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Samples.Conference.Registrations.Application.Sessions;
using YAF.Samples.Conference.Registrations.Application.Sessions.IntegrationEvents;
using YAF.Samples.Conference.Registrations.Application.Sessions.RefreshSessionSummary;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Sessions;

public sealed class KeepSessionSummaryTests
{
    private static readonly DateTimeOffset s_start = new(2027, 5, 12, 9, 0, 0, TimeSpan.Zero);

    private static readonly MessageContext s_context =
        new(MessageId.New(), "conference.catalog.session-published.v1", "registrations.session-summary", 1, s_start, null);

    private readonly SessionPublishedV1 _published = new(Guid.NewGuid(), "Domain modelling", s_start, 30);

    [Fact]
    public async Task Handle_DispatchesRefreshSessionSummaryWithTheEventsValuesAsync()
    {
        var dispatcher = new RecordingDispatcher(Result.Success());

        var result = await new KeepSessionSummary(dispatcher).HandleAsync(_published, s_context, TestContext.Current.CancellationToken);

        result.ShouldSucceed();
        dispatcher.Sent.Should().Equal(
            new RefreshSessionSummaryCommand(new SessionSummary(SessionId.From(_published.SessionId), "Domain modelling", s_start, 30)));
    }

    // Records what is sent and answers each request with the given outcome.
    private sealed class RecordingDispatcher(Result outcome) : IDispatcher
    {
        public List<object> Sent { get; } = [];

        public ValueTask<TResult> SendAsync<TResult>(IRequest<TResult> request, CancellationToken ct = default)
        {
            Sent.Add(request);
            return ValueTask.FromResult((TResult)(object)outcome);
        }

        public IAsyncEnumerable<TItem> StreamAsync<TItem>(IStreamQuery<TItem> query, CancellationToken ct = default) =>
            throw new NotSupportedException("The consumer streams nothing.");
    }
}
