using YAF.Application.Validation;

namespace ParityApp.Probes;

internal sealed class ValidationProbeValidator : Validator<ValidationProbe>
{
    public ValidationProbeValidator()
    {
        Rule(x => x.Name).NotEmpty(ProbeErrors.NameRequired);
        Rule(x => x.Count).Must(count => count > 0, ProbeErrors.CountNotPositive);
    }
}
