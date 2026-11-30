using YAF.Domain.Events;

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures;

internal sealed record CourseChanged(CourseId Course) : DomainEvent;
