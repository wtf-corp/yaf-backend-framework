namespace ParityApp.Items;

// The outcome of CreateItemCommand and SubmitItemCommand: the new item's id, which the hosts put in the Location of the 201.
public sealed record ItemCreated(ItemId Id);
