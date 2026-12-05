using Microsoft.Extensions.Options;

namespace YAF.Application.Authorization;

// The generated validator that AddYafOptions requires; it checks the data annotations. Step-up has no other rule: empty lists require none.
[OptionsValidator]
internal sealed partial class StepUpOptionsValidator : IValidateOptions<StepUpOptions>;
