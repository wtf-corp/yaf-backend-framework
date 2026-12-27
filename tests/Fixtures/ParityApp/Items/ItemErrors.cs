using YAF.Core.Results;

namespace ParityApp.Items;

internal abstract class ItemErrors : IErrorCatalog
{
    public static readonly ErrorDescriptor NotFound = Error.NotFound("The item was not found.");
}
