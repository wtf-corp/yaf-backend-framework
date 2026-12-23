using Microsoft.Extensions.Options;

namespace YAF.Infrastructure.Idempotency;

// The generated validator that AddYafOptions requires: the positive retention. No key is required.
[OptionsValidator]
internal sealed partial class IdempotencyOptionsValidator : IValidateOptions<IdempotencyOptions>;
