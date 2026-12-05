using Microsoft.Extensions.Options;

namespace YAF.Http.Authentication;

// The generated validator that AddYafOptions requires; it checks the data annotations, that is that Auth:Jwt:Algorithms is not empty (an
// empty list of valid algorithms would allow any). The rules of 09 §3 stay the hand-written checks of JwtAuthOptionsValidation and
// DevelopmentIssuer, which keep their messages.
[OptionsValidator]
internal sealed partial class JwtAuthOptionsValidator : IValidateOptions<JwtAuthOptions>;
