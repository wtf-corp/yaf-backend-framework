using YAF.Persistence.EfCore;

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures;

[MementoData]
internal sealed partial class CourseData : Course.IMemento;
