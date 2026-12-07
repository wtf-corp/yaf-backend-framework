using Microsoft.Extensions.Options;

namespace YAF.Http.Authentication;

// The generated validator that AddYafOptions requires; it checks the data annotations. The generator needs one: [Required] on the switch,
// which a bool always meets. A value that is not true or false fails in the binder. What enabling API keys requires, the store and the key
// ring, is checked by RequiredExtensionPoints and the key ring's startup check.
[OptionsValidator]
internal sealed partial class ApiKeyAuthOptionsValidator : IValidateOptions<ApiKeyAuthOptions>;
