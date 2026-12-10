namespace Persistence.EfCore.PostgreSql.Tests.Messaging.InboxFixtures;

// The request StoreCourseOnCourseRequested sends to store the course, by its authorization marker.
internal enum CourseRequest
{
    SystemOnly,
    UserScoped,
    RequiresPermission,
}
