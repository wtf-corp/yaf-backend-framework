using YAF.Application.Authorization;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging.InboxFixtures;

// The feature of EnrolCourseHandler's permission (YAF4003), which HolderPrivilegeSource grants.
internal abstract class InboxCapabilities : ICapabilityCatalog
{
    public static readonly Feature Courses = Feature.Define("courses", Permission.Define("enrol"));
}
