using Microsoft.Extensions.Options;

namespace YAF.Application.Configuration;

// The generated validator that AddYafOptions requires; it checks the data annotations. There is no other rule: a listed key that names no
// registered switch acknowledges nothing.
[OptionsValidator]
internal sealed partial class SecurityOptionsValidator : IValidateOptions<SecurityOptions>;
