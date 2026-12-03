using YAF.Core.Results;

namespace YAF.Application.Input;

/// <summary>The errors with which the input guard refuses a command.</summary>
public sealed class InputErrors : IErrorCatalog
{
    /// <summary>
    /// The error of a string that holds a control character other than tab, carriage return and line feed, or an unpaired surrogate: code
    /// <c>core.input.invalid_characters</c>, kind <see cref="ErrorKind.Validation"/>, with the member's path as its target.
    /// </summary>
    [ErrorCode("core.input.invalid_characters")]
    public static readonly ErrorDescriptor InvalidCharacters = Error.Validation("The text contains characters that are not allowed.");

    private InputErrors()
    {
    }
}
