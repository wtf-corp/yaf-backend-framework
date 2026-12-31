using YAF.Core.Results;

namespace YAF.Http;

/// <summary>
/// The errors that <c>YAF.Http</c> itself reports: for a request its endpoint did not answer because an exception escaped it, and for a
/// request whose tenant or token is refused, that is over a rate limit, that lacks a required <c>If-Match</c>, whose idempotency key is malformed or whose list query names what the list does not accept, before
/// it reaches the endpoint.
/// </summary>
public sealed class HttpErrors : IErrorCatalog
{
    /// <summary>
    /// The error of a request that could not be read, a malformed JSON body among them (a
    /// <see cref="Microsoft.AspNetCore.Http.BadHttpRequestException"/>): code <c>core.request.malformed</c>, kind
    /// <see cref="ErrorKind.Validation"/>.
    /// </summary>
    [ErrorCode("core.request.malformed")]
    public static readonly ErrorDescriptor MalformedRequest = Error.Validation("The request could not be read.");

    /// <summary>
    /// The error of a request whose endpoint threw any other exception: code <c>core.request.unhandled</c>, kind
    /// <see cref="ErrorKind.Failure"/>, so that the response shows the generic detail and the trace id, and the exception goes to the log only.
    /// </summary>
    [ErrorCode("core.request.unhandled")]
    public static readonly ErrorDescriptor Unhandled = Error.Failure("An unexpected error occurred.");

    /// <summary>
    /// The error of a request whose tenant id, from the source <see cref="Authentication.TenantResolutionOptions"/> names or from its route or
    /// query, is not a UUID: code <c>core.tenant.malformed</c>, kind <see cref="ErrorKind.Validation"/>.
    /// </summary>
    [ErrorCode("core.tenant.malformed")]
    public static readonly ErrorDescriptor MalformedTenant = Error.Validation("The tenant id is not valid.");

    /// <summary>
    /// The error of a request whose route or query names a tenant other than its own, on an endpoint without
    /// <see cref="Authorization.CrossTenantAttribute"/>: code <c>core.tenant.mismatch</c>, kind <see cref="ErrorKind.Validation"/>.
    /// </summary>
    [ErrorCode("core.tenant.mismatch")]
    public static readonly ErrorDescriptor TenantMismatch = Error.Validation("The tenant in the address differs from the tenant of the request.");

    /// <summary>
    /// The error of a request whose bearer token was refused, for any reason of its validation (signature, issuer, audience, lifetime,
    /// algorithm or type): code <c>core.authentication.invalid_token</c>, kind <see cref="ErrorKind.Unauthenticated"/>. The response does not
    /// say which check failed.
    /// </summary>
    [ErrorCode("core.authentication.invalid_token")]
    public static readonly ErrorDescriptor InvalidToken = Error.Unauthenticated("The credentials were not accepted.");

    /// <summary>
    /// The error of a request over a rate limit of <see cref="RateLimiting.RateLimitingOptions"/>, answered with <c>429</c> and a
    /// <c>Retry-After</c> header: code <c>core.request.rate_limited</c>, kind <see cref="ErrorKind.RateLimited"/>.
    /// </summary>
    [ErrorCode("core.request.rate_limited")]
    public static readonly ErrorDescriptor RateLimited = Error.RateLimited("Too many requests. Try again later.");

    /// <summary>
    /// The error of a request that presents a credential from a client address over the limit of refused credentials,
    /// <see cref="RateLimiting.RateLimitingOptions.FailedCredentials"/>, answered with <c>429</c> and a <c>Retry-After</c> header before the
    /// credential is checked: code <c>core.authentication.throttled</c>, kind <see cref="ErrorKind.RateLimited"/>.
    /// </summary>
    [ErrorCode("core.authentication.throttled")]
    public static readonly ErrorDescriptor CredentialsThrottled = Error.RateLimited("Too many refused credentials. Try again later.");

    /// <summary>
    /// The error of a <c>PUT</c>, <c>PATCH</c> or <c>DELETE</c> without an <c>If-Match</c> header on an endpoint that dispatches a request
    /// marked <see cref="YAF.Application.Pipeline.RequiresIfMatchAttribute"/>, or on any endpoint that dispatches a request when
    /// <see cref="HttpOptions.RequireIfMatch"/> is on, answered before binding: code <c>core.request.if_match_required</c>, kind
    /// <see cref="ErrorKind.PreconditionFailed"/>.
    /// </summary>
    [ErrorCode("core.request.if_match_required")]
    public static readonly ErrorDescriptor IfMatchRequired = Error.PreconditionFailed("The request must send the version it read in If-Match.");

    /// <summary>
    /// The error of a <c>POST</c> whose <c>Idempotency-Key</c> header is not one value of 1 to 128 visible ASCII characters, answered after
    /// authorization and before binding: code <c>core.idempotency.malformed_key</c>, kind <see cref="ErrorKind.Validation"/>.
    /// </summary>
    [ErrorCode("core.idempotency.malformed_key")]
    public static readonly ErrorDescriptor MalformedIdempotencyKey = Error.Validation("The idempotency key must be 1 to 128 visible ASCII characters.");

    /// <summary>
    /// The error of a request to a list endpoint declared with <see cref="Collections.ListQueryAttribute"/> whose query holds a name other
    /// than <c>limit</c>, <c>after</c>, <c>sort</c>, the declared filters and the tenant parameter that
    /// <see cref="Authentication.TenantResolutionOptions.RouteParameter"/> names, answered before binding: code
    /// <c>core.request.unknown_query_parameter</c>, kind <see cref="ErrorKind.Validation"/>. On a list with
    /// <see cref="Authorization.CrossTenantAttribute"/> the tenant parameter is refused with it too.
    /// </summary>
    [ErrorCode("core.request.unknown_query_parameter")]
    public static readonly ErrorDescriptor UnknownQueryParameter = Error.Validation("The query holds a parameter the list does not accept.");

    /// <summary>
    /// The error of a request to a list endpoint declared with <see cref="Collections.ListQueryAttribute"/> whose <c>sort</c> names a field
    /// the attribute does not declare, answered before binding: code <c>core.request.unknown_sort_field</c>, kind
    /// <see cref="ErrorKind.Validation"/>.
    /// </summary>
    [ErrorCode("core.request.unknown_sort_field")]
    public static readonly ErrorDescriptor UnknownSortField = Error.Validation("The list cannot be sorted by a field the query names.");

    private HttpErrors()
    {
    }
}
