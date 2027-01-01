using YAF.Application.Validation;

namespace ParityApp.Items;

// The name as its column takes it: not empty and at most 200 characters.
internal sealed class SubmitItemValidator : Validator<SubmitItemCommand>
{
    public SubmitItemValidator() => Rule(x => x.Name).NotEmpty(ItemErrors.NameRequired).MaxLength(200, ItemErrors.NameTooLong);
}
