using System.Buffers;
using System.Buffers.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application.Security.Protection;

namespace YAF.Infrastructure.Cryptography;

// The generated validator that AddYafOptions requires; it checks the data annotations, that is that SubjectKeyCacheSeconds is positive.
// The rules of 09 §6 and 10 §1 rule 7 are the hand-written checks of EncryptionOptionsValidation below.
[OptionsValidator]
internal sealed partial class EncryptionOptionsValidator : IValidateOptions<EncryptionOptions>;

// Refuses, each naming its key and never quoting a value: a key that is not base64, a key id outside [a-z0-9-]{1,32} (09 §6), and a key
// provider that no package registered (10 §1 rule 7). Whether a ring has a usable current key is the key ring's startup check.
internal sealed class EncryptionOptionsValidation(IServiceProviderIsKeyedService keyedServices) : IValidateOptions<EncryptionOptions>
{
    private const int MaxKeyIdLength = 32;

    private static readonly SearchValues<char> s_keyIdChars = SearchValues.Create("abcdefghijklmnopqrstuvwxyz0123456789-");

    public ValidateOptionsResult Validate(string? name, EncryptionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string> failures = [];
        if (options.KeyProvider is not { Length: > 0 } provider || !keyedServices.IsKeyedService(typeof(IKeyProvider), provider))
        {
            failures.Add(
                $"Encryption:KeyProvider is '{options.KeyProvider}', and no key provider is registered under that key. Use 'configuration', or "
                + "reference the package of the provider, such as YAF.Cryptography.AwsKms, and call its Add method.");
        }

        foreach (var (purpose, ring) in options.Keys)
        {
            foreach (var (id, key) in ring)
            {
                var configurationKey = $"Encryption:Keys:{purpose}:{id}";
                if (id.Length is 0 or > MaxKeyIdLength || id.AsSpan().ContainsAnyExcept(s_keyIdChars))
                {
                    failures.Add($"{configurationKey}: a key id is [a-z0-9-]{{1,32}}.");
                }

                if (!Base64.IsValid(key))
                {
                    failures.Add($"{configurationKey} is not base64.");
                }
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
