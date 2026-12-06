using Microsoft.Extensions.Options;

namespace YAF.Persistence.EfCore;

// The generated validator that AddYafOptions requires; it checks the data annotations. The generator needs one: [Required] on the switch,
// which a bool always meets. A value that is not true or false fails in the binder, and the switch itself is checked by the unsafe-option
// check of AddYafUnsafeOption.
[OptionsValidator]
internal sealed partial class PersistenceOptionsValidator : IValidateOptions<PersistenceOptions>;
