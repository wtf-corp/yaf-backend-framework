using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace YAF.Infrastructure.Jobs;

// The generated validator that AddYafOptions requires: the ranges, the durations and the queues of Jobs:Queues. No key is required.
[OptionsValidator]
internal sealed partial class JobsOptionsValidator : IValidateOptions<JobsOptions>;

// The annotation of JobsOptions.Queues, since a range checks one value, not the values of a dictionary. The message names the key of the
// first queue that fails, never its value.
[AttributeUsage(AttributeTargets.Property)]
internal sealed class ValidQueuesAttribute : ValidationAttribute
{
    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext) =>
        value is IDictionary<string, JobQueueOptions> queues
            && queues.FirstOrDefault(queue => queue.Value is not { MaxConcurrency: >= 1 }) is { Key: { } name }
            ? new ValidationResult($"Jobs:Queues:{name}:MaxConcurrency: at least 1.", [validationContext.MemberName ?? nameof(JobsOptions.Queues)])
            : ValidationResult.Success;
}
