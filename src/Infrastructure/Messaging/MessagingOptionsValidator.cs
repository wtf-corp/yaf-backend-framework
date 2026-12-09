using Microsoft.Extensions.Options;

namespace YAF.Infrastructure.Messaging;

// The generated validator that AddYafOptions requires: the ranges, the durations and the topology mode, in every host. No member is
// [Required]; the keys a publishing or consuming host needs are checked by MessagingOptionsValidation.
[OptionsValidator]
internal sealed partial class MessagingOptionsValidator : IValidateOptions<MessagingOptions>;

// Refuses a missing Messaging:App, Messaging:Service or Messaging:Transport, naming the key and quoting no value. A migrator host neither
// publishes nor consumes, so it is checked for none of them (plan 0027, decision log of 2026-12-09 on #1422).
internal sealed class MessagingOptionsValidation(bool isMigrator) : IValidateOptions<MessagingOptions>
{
    public ValidateOptionsResult Validate(string? name, MessagingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        (string Key, string? Value)[] required =
            [("Messaging:App", options.App), ("Messaging:Service", options.Service), ("Messaging:Transport", options.Transport)];
        string[] failures = isMigrator
            ? []
            : [.. required.Where(key => string.IsNullOrWhiteSpace(key.Value)).Select(key => $"{key.Key} is not set; AddYafMessaging needs it.")];
        return failures.Length == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
