using Microsoft.Extensions.Options;

namespace YAF.Infrastructure.Telemetry;

// The generated validator that AddYafOptions requires; it checks that the sampling section is there. The sampling switch has no rule of its
// own.
[OptionsValidator]
internal sealed partial class TelemetryOptionsValidator : IValidateOptions<TelemetryOptions>;
