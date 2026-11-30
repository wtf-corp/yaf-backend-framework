using YAF.Domain;

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures;

internal sealed record CourseFormat : Enumeration<CourseFormat>
{
    public static readonly CourseFormat Lecture = new("lecture", "Lecture");
    public static readonly CourseFormat Workshop = new("workshop", "Workshop");

    private CourseFormat(string code, string name)
        : base(code, name)
    {
    }
}
