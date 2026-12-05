using Microsoft.Extensions.Options;

namespace YAF.Http;

// The generated validator that AddYafOptions requires; it checks the data annotations. The rule that Http:ProblemDetails:TypeBaseUri is
// absolute stays the hand-written check in AddYafHttp, which keeps its message.
[OptionsValidator]
internal sealed partial class ProblemDetailsOptionsValidator : IValidateOptions<ProblemDetailsOptions>;
