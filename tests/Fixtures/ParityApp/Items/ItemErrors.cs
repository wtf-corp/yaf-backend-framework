using YAF.Core.Results;

namespace ParityApp.Items;

// The errors of the items. The name's codes are pinned under "item", since the probes' own name error already has parity.name_required.
internal abstract class ItemErrors : IErrorCatalog
{
    public static readonly ErrorDescriptor NotFound = Error.NotFound("The item was not found.");

    [ErrorCode("parity.item.name_required")]
    public static readonly ErrorDescriptor NameRequired = Error.Validation("An item needs a name.");

    [ErrorCode("parity.item.name_too_long")]
    public static readonly ErrorDescriptor NameTooLong = Error.Validation("An item's name has at most 200 characters.");
}
