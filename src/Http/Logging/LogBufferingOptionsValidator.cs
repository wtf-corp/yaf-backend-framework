using Microsoft.Extensions.Options;

namespace YAF.Http.Logging;

// The generated validator that AddYafOptions requires; it checks the data annotations. The generator needs one: [Required] on the switch,
// which a bool always meets. A value that is not true or false fails in the binder.
[OptionsValidator]
internal sealed partial class LogBufferingOptionsValidator : IValidateOptions<LogBufferingOptions>;
