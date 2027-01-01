using YAF.Application.Validation;

namespace ParityApp.Items;

// The name as its column takes it: not empty and at most 200 characters.
internal sealed class CreateItemValidator : Validator<CreateItemCommand>
{
    public CreateItemValidator() => Rule(x => x.Name).NotEmpty(ItemErrors.NameRequired).MaxLength(200, ItemErrors.NameTooLong);
}
