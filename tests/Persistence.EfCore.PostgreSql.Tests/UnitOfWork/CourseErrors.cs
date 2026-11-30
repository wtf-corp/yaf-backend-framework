using YAF.Core.Results;

namespace Persistence.EfCore.PostgreSql.Tests.UnitOfWork;

// The error the refusing work and handler return.
internal abstract class CourseErrors : IErrorCatalog
{
    public static readonly ErrorDescriptor Refused = Error.Failure("The course change was refused.");
}
