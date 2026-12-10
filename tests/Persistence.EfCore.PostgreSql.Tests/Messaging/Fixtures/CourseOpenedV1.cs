using System.Text.Json.Serialization;
using YAF.Core.Messaging;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging.Fixtures;

// The integration event the outbox store tests publish (plan 0027, T29), and the source-generated context of this assembly's events.
[IntegrationEvent("tests.course-opened", 1)]
internal sealed record CourseOpenedV1(string Title) : IIntegrationEvent;

[JsonSerializable(typeof(CourseOpenedV1))]
internal sealed partial class CourseEventsContext : JsonSerializerContext;
