using YAF.Core.Classification;

namespace ParityApp.Controllers.Controllers;

/// <summary>The body of <c>PUT /items/{id}</c>: the item's new name and description.</summary>
/// <param name="Name">The item's new name.</param>
/// <param name="Description">The item's new description, or none.</param>
internal sealed record ReplaceItemBody([property: PublicData] string Name, [property: PublicData] string? Description);
