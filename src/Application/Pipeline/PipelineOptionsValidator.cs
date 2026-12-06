using Microsoft.Extensions.Options;

namespace YAF.Application.Pipeline;

// The generated validator that AddYafOptions requires; it checks that a set default timeout is positive and within what a timer measures.
[OptionsValidator]
internal sealed partial class PipelineOptionsValidator : IValidateOptions<PipelineOptions>;
