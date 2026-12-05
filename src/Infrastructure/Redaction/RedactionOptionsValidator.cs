using Microsoft.Extensions.Options;

namespace YAF.Infrastructure.Redaction;

// The generated validator that AddYafOptions requires; it checks the data annotations, that is that a key that is set is base64 of at least
// 44 characters. That a key needs its id is a hand-written rule of AddYafRedaction; whether a key is required at all depends on the
// environment and is the policy's startup check.
[OptionsValidator]
internal sealed partial class RedactionOptionsValidator : IValidateOptions<RedactionOptions>;
