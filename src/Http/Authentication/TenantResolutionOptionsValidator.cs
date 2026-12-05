using Microsoft.Extensions.Options;

namespace YAF.Http.Authentication;

// The generated validator that AddYafOptions requires; it checks the data annotations, that is that TenantResolution:Source is one of the
// sources. That rule, and that the header and the route parameter are named, stay the hand-written checks of TenantResolution.Register,
// which keep their messages.
[OptionsValidator]
internal sealed partial class TenantResolutionOptionsValidator : IValidateOptions<TenantResolutionOptions>;
