using Microsoft.Extensions.Options;

namespace YAF.Persistence.EfCore.Audit;

// The generated validator that AddYafOptions requires: it checks that Audit:SealLagThreshold and Audit:SealInterval are positive.
[OptionsValidator]
internal sealed partial class AuditOptionsValidator : IValidateOptions<AuditOptions>;
