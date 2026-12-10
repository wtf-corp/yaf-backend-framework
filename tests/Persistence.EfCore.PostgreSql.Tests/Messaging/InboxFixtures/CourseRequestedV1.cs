using System.Text.Json.Serialization;
using YAF.Core.Messaging;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging.InboxFixtures;

// The event the consumers of InboxHost take, delivered as from another service. What the handlers do is in the event, so that each test's
// message decides it and the host holds no state of a test: which request the store handler sends, and which consumer fails.
[IntegrationEvent("tests.inbox.course-requested", 1)]
internal sealed record CourseRequestedV1(Guid CourseId, string Title, CourseRequest Request) : IIntegrationEvent
{
    // The consumer that returns a failure after its work, if any.
    public string? FailIn { get; init; }
}

[JsonSerializable(typeof(CourseRequestedV1))]
internal sealed partial class InboxEventsContext : JsonSerializerContext;
