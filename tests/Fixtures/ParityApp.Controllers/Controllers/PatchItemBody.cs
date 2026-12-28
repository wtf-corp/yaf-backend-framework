using YAF.Core;
using YAF.Core.Classification;

namespace ParityApp.Controllers.Controllers;

/// <summary>The body of <c>PATCH /items/{id}</c>: the members to change, each left out when not supplied.</summary>
/// <param name="Name">The item's new name, when supplied.</param>
/// <param name="Description">The item's new description, when supplied; <see langword="null"/> clears it.</param>
internal sealed record PatchItemBody([property: PublicData] Optional<string> Name, [property: PublicData] Optional<string?> Description);
