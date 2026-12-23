using YAF.Core.Ids;

namespace YAF.Application.Context;

/// <summary>What an entry point knows when it begins a scope, from which the scope's <see cref="IExecutionContext"/> is made.</summary>
/// <param name="TenantId">The tenant the scope works for, if any. Never the empty id, which stands for "no tenant".</param>
/// <param name="Actor">The principal that acts.</param>
/// <param name="Initiator">The user who started the operation, for asynchronous work; audit only.</param>
/// <param name="CorrelationId">The id of the flow of work.</param>
/// <param name="Origin">The kind of entry point, such as <c>http</c> or <c>job</c>.</param>
public sealed record ExecutionContextSeed(TenantId? TenantId, Principal Actor, PrincipalRef? Initiator, CorrelationId CorrelationId, string Origin)
{
    private static readonly IReadOnlySet<TenantId> s_noTenants = new HashSet<TenantId>().AsReadOnly();

    /// <summary>Gets the tenant the scope works for, if any.</summary>
    /// <exception cref="ArgumentException">The value is the empty tenant id.</exception>
    public TenantId? TenantId { get; init => field = NotEmpty(value, nameof(TenantId)); } = NotEmpty(TenantId, nameof(TenantId));

    /// <summary>Gets the tenants whose data the scope may also read, when the entry point granted a widened read scope; empty by default.</summary>
    /// <exception cref="ArgumentException">The set holds the empty tenant id.</exception>
    public IReadOnlySet<TenantId> AdditionalTenants
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value.Contains(Empty) ? throw new ArgumentException("The empty tenant id is no tenant.", nameof(AdditionalTenants)) : value;
        }
    } = s_noTenants;

    /// <summary>Gets the idempotency key the client sent with the request, taken as sent; <see langword="null"/> when there is none.</summary>
    /// <remarks>Only an entry point that receives such a key sets it, such as the HTTP middleware for a <c>POST</c> with an <c>Idempotency-Key</c> header. Its format is checked later in the pipeline, not here.</remarks>
    /// <exception cref="ArgumentException">The value is the empty string.</exception>
    public string? IdempotencyKey
    {
        get;
        init => field = value is { Length: 0 } ? throw new ArgumentException("An idempotency key is not empty; leave it null when there is none.", nameof(IdempotencyKey)) : value;
    }

    private static TenantId Empty => Core.Ids.TenantId.From(Guid.Empty);

    private static TenantId? NotEmpty(TenantId? tenant, string paramName) =>
        tenant == Empty ? throw new ArgumentException("The empty tenant id is no tenant.", paramName) : tenant;
}
