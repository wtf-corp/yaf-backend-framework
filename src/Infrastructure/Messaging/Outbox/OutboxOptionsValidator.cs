using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;
using YAF.Core.Messaging;

namespace YAF.Infrastructure.Messaging.Outbox;

// The generated validator that AddYafOptions requires: the ranges, the durations and the values of Outbox:OnParked. No key is required.
[OptionsValidator]
internal sealed partial class OutboxOptionsValidator : IValidateOptions<OutboxOptions>;

// The annotation of OutboxOptions.OnParked, since EnumDataType checks one value, not the values of a dictionary.
[AttributeUsage(AttributeTargets.Property)]
internal sealed class DefinedOnParkedValuesAttribute() : ValidationAttribute("Outbox:OnParked: each value is Block or SkipAndContinue.")
{
    public override bool IsValid(object? value) => value is not IDictionary<string, OnParked> entries || entries.Values.All(Enum.IsDefined);
}
