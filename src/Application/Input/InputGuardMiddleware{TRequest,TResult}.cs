using YAF.Application.Pipeline;
using YAF.Core.Results;

namespace YAF.Application.Input;

/// <summary>
/// The input guard: checks every string of a command and refuses the command with <see cref="InputErrors.InvalidCharacters"/> when one holds
/// a control character other than tab, carriage return and line feed, or an unpaired surrogate (<c>04</c> §3 step 5, <c>09</c> §7).
/// </summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResult">The request's result type.</typeparam>
/// <remarks>
/// <para>
/// The guard never alters the request: text such as <c>a &lt; b</c> or a name with an ampersand reaches the handler exactly as the caller
/// sent it. It reads the public readable properties of the request, of nested objects and of the items of sequences and the keys and values
/// of dictionaries, to a depth of 32; a value nested deeper is refused, since its strings cannot be checked. Each refused string is one error,
/// whose target is the member's camelCase path, as validation writes it (<c>speakers[1].email</c>); a dictionary's entries are reported at
/// the dictionary's path, so that no input is reflected in the error. Types of the <c>System</c> namespaces other than strings and
/// collections are not read.
/// </para>
/// <para>A query passes unchecked: the guard applies to commands only.</para>
/// </remarks>
public sealed class InputGuardMiddleware<TRequest, TResult> : IRequestMiddleware<TRequest, TResult>
    where TRequest : IRequest<TResult>
    where TResult : IResult
{
    private static readonly bool s_isCommand = typeof(ICommand<TResult>).IsAssignableFrom(typeof(TRequest));

    /// <summary>Runs the rest of the pipeline when every string of the command is acceptable.</summary>
    /// <param name="request">The request; it is read, never changed.</param>
    /// <param name="next">The rest of the pipeline.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>
    /// A failure with one <see cref="InputErrors.InvalidCharacters"/> error per refused string; otherwise the result of <paramref name="next"/>.
    /// </returns>
    public ValueTask<TResult> InvokeAsync(TRequest request, RequestDelegate<TResult> next, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(next);
        if (!s_isCommand)
        {
            return next(ct);
        }

        var targets = StringReader.InvalidTargets(request);
        return targets.Count == 0
            ? next(ct)
            : ValueTask.FromResult(ResultFactory.Failure<TResult>([.. targets.Select(InputErrors.InvalidCharacters.At)]));
    }
}
