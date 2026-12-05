using Microsoft.Extensions.Options;

namespace YAF.Application.Authorization;

// The generated validator that AddYafOptions requires; it checks the data annotations. The rules on the lifetime, the stale window and the
// number of entries stay the hand-written checks in AddYafApplication, which keep their keys and messages.
[OptionsValidator]
internal sealed partial class PrivilegeCacheOptionsValidator : IValidateOptions<PrivilegeCacheOptions>;
