using Microsoft.Extensions.Options;

namespace YAF.Http;

// The generated validator that AddYafOptions requires; it checks the data annotations. The rule that Http:ValidationStatusCode is 400 or 422
// stays the hand-written check in AddYafHttp, which keeps its message.
[OptionsValidator]
internal sealed partial class HttpOptionsValidator : IValidateOptions<HttpOptions>;
