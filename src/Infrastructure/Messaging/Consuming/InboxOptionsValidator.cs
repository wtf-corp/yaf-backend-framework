using Microsoft.Extensions.Options;

namespace YAF.Infrastructure.Messaging.Consuming;

// The generated validator that AddYafOptions requires: the positive retention and delivery limit. No key is required.
[OptionsValidator]
internal sealed partial class InboxOptionsValidator : IValidateOptions<InboxOptions>;
