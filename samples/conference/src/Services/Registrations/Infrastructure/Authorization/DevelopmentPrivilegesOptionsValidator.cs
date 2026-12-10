using Microsoft.Extensions.Options;

namespace YAF.Samples.Conference.Registrations.Infrastructure.Authorization;

/// <summary>Validates <see cref="DevelopmentPrivilegesOptions"/> at startup: every grant is written as <c>feature.permission</c>.</summary>
[OptionsValidator]
internal sealed partial class DevelopmentPrivilegesOptionsValidator : IValidateOptions<DevelopmentPrivilegesOptions>;
