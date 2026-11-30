using YAF.Core.Results;

namespace Http.MinimalApis.Tests.Results;

internal abstract class ResultErrors : IErrorCatalog
{
    public static readonly ErrorDescriptor TitleRequired = Error.Validation("A session needs a title.");
}
