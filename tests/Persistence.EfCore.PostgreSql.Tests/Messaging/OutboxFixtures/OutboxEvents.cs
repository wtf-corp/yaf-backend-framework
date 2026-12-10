using System.Text.Json.Serialization;
using YAF.Core.Classification;
using YAF.Core.Messaging;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging.OutboxFixtures;

// The integration events the outbox acceptance tests publish (plan 0027, T35): one with a sequence number, so that the order of a key can be
// read, and one with a classified member, whose payload the outbox encrypts in its row (06 §3).
[IntegrationEvent("tests.outbox.course-announced", 1)]
internal sealed record CourseAnnouncedV1(int Sequence) : IIntegrationEvent;

[IntegrationEvent("tests.outbox.learner-invited", 1)]
internal sealed record LearnerInvitedV1([property: PersonalData(PersonalDataCategory.Contact)] string Email) : IIntegrationEvent;

[JsonSerializable(typeof(CourseAnnouncedV1))]
[JsonSerializable(typeof(LearnerInvitedV1))]
internal sealed partial class OutboxEventsContext : JsonSerializerContext;
