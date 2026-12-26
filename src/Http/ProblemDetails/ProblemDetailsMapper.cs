using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.Options;
using YAF.Application.Idempotency;
using YAF.Application.Telemetry;
using YAF.Core.Results;

namespace YAF.Http;

/// <summary>
/// The mapping of <c>03</c> §4: status from the most severe kind, <c>type</c> from the base URI and the code. Each error argument passes
/// through the redactor of its runtime type's classification (<c>12</c> §3); an unclassified primitive is kept as it is, any other
/// unclassified value is redacted as an unknown classification, which the policy erases.
/// </summary>
/// <remarks>A problem of <see cref="IdempotencyErrors.InProgress"/> also sets <c>Retry-After: 1</c> on the response (<c>08</c> §3).
/// A host without an <see cref="IRedactorProvider"/> (no <c>AddYafApplication</c>) gets the erasing fallback of <c>12</c> §3.</remarks>
internal sealed class ProblemDetailsMapper(
    IOptions<HttpOptions> httpOptions,
    IOptions<ProblemDetailsOptions> problemDetailsOptions,
    IRedactorProvider? redactors = null)
    : IProblemDetailsMapper
{
    private const string GenericDetail = "An unexpected error occurred.";

    private readonly IRedactorProvider _redactors = redactors ?? new ErasingRedactorProvider();

    private readonly int _validationStatusCode = httpOptions.Value.ValidationStatusCode;

    private readonly string _typeBaseUri = problemDetailsOptions.Value.TypeBaseUri.AbsoluteUri;

    public ProblemDetails Map(IReadOnlyList<Error> errors, HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(errors);
        ArgumentNullException.ThrowIfNull(httpContext);
        if (errors.Count == 0)
        {
            throw new ArgumentException("A problem document needs at least one error.", nameof(errors));
        }

        var deciding = errors[0];
        foreach (var error in errors)
        {
            if (Severity(error.Kind) < Severity(deciding.Kind))
            {
                deciding = error;
            }
        }

        var status = StatusOf(deciding.Kind);
        var problem = new ProblemDetails
        {
            Type = _typeBaseUri + deciding.Code,
            Title = ReasonPhrases.GetReasonPhrase(status),
            Status = status,
            Detail = Shown(deciding).Message,
            Instance = httpContext.Request.Path.Value,
        };
        problem.Extensions["code"] = deciding.Code;
        problem.Extensions["traceId"] = Activity.Current?.TraceId.ToHexString() ?? httpContext.TraceIdentifier;
        problem.Extensions["errors"] = errors.Select(Shown).ToList();
        if (deciding.Code == IdempotencyErrors.InProgress.Code)
        {
            // 08 §3 and Q3: the second request is refused at once rather than waiting for the first, so it is told when to try again.
            httpContext.Response.Headers.RetryAfter = "1";
        }

        return problem;
    }

    // A kind outside the enumeration maps to 500 like Failure, so its message is hidden too (fail closed).
    private ProblemDetailsError Shown(Error error) => error.Kind == ErrorKind.Failure || !Enum.IsDefined(error.Kind)
        ? new ProblemDetailsError(error.Code, GenericDetail, error.Target, ReadOnlyDictionary<string, object?>.Empty)
        : new ProblemDetailsError(error.Code, error.Message, error.Target, Redacted(error.Arguments));

    // 03 §2: error arguments are counts and limits, so a primitive (text, a number, a date, an enum value) that no attribute classifies
    // is shown as it is.
    private static bool IsPrimitive(Type type) => type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal)
        || type == typeof(Guid) || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly)
        || type == typeof(TimeOnly) || type == typeof(TimeSpan);

    private ReadOnlyDictionary<string, object?> Redacted(IReadOnlyDictionary<string, object?> arguments)
    {
        var redacted = new Dictionary<string, object?>(arguments.Count, StringComparer.Ordinal);
        foreach (var (name, value) in arguments)
        {
            redacted[name] = value is null ? null : Redacted(value);
        }

        return redacted.AsReadOnly();
    }

    private object Redacted(object value)
    {
        var type = value.GetType();
        var classifications = type.GetCustomAttributes<DataClassificationAttribute>(inherit: true)
            .Select(static attribute => attribute.Classification)
            .ToList();
        if (classifications.Count == 0 && IsPrimitive(type))
        {
            return value;
        }

        var redactor = _redactors.GetRedactor(
            classifications.Count == 0 ? new DataClassificationSet(DataClassification.Unknown) : new DataClassificationSet(classifications));
        return redactor is NullRedactor ? value : redactor.Redact(value, null, CultureInfo.InvariantCulture);
    }

    // 03 §4: the lower the number, the more severe the kind.
    private static int Severity(ErrorKind kind) => kind switch
    {
        ErrorKind.Unauthenticated => 0,
        ErrorKind.Forbidden => 1,
        ErrorKind.RateLimited => 2,
        ErrorKind.Unavailable => 3,
        ErrorKind.Failure => 4,
        ErrorKind.PreconditionFailed => 5,
        ErrorKind.Conflict => 6,
        ErrorKind.NotFound => 7,
        ErrorKind.Validation => 8,
        _ => 4,
    };

    private int StatusOf(ErrorKind kind) => kind switch
    {
        ErrorKind.Validation => _validationStatusCode,
        ErrorKind.Unauthenticated => StatusCodes.Status401Unauthorized,
        ErrorKind.Forbidden => StatusCodes.Status403Forbidden,
        ErrorKind.NotFound => StatusCodes.Status404NotFound,
        ErrorKind.Conflict => StatusCodes.Status409Conflict,
        ErrorKind.PreconditionFailed => StatusCodes.Status412PreconditionFailed,
        ErrorKind.RateLimited => StatusCodes.Status429TooManyRequests,
        ErrorKind.Unavailable => StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status500InternalServerError,
    };
}
