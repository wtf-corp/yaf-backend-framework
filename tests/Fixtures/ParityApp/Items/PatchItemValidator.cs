using YAF.Application.Validation;

namespace ParityApp.Items;

// The name as its column takes it, not empty and at most 200 characters, only when the patch supplies it. The rule is on the optional
// itself, so that the error's target is "name", as the other commands name it.
internal sealed class PatchItemValidator : Validator<PatchItemCommand>
{
    public PatchItemValidator() => Rule(x => x.Name)
        .Must(name => !name.HasValue || !string.IsNullOrWhiteSpace(name.Value), ItemErrors.NameRequired)
        .Must(name => !name.HasValue || name.Value.Length <= 200, ItemErrors.NameTooLong);
}
