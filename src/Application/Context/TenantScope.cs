using YAF.Core.Ids;

namespace YAF.Application.Context;

/// <summary>Reads the tenant and the additional tenants from the resolved accessor's current context; no context, no tenant.</summary>
internal sealed class TenantScope(IExecutionContextAccessor accessor) : ITenantScope
{
    private static readonly IReadOnlySet<TenantId> s_noTenants = new HashSet<TenantId>().AsReadOnly();

    public TenantId? TenantId => Current?.TenantId;

    public IReadOnlySet<TenantId> AdditionalTenants => Current?.AdditionalTenants ?? s_noTenants;

    public bool IsCrossTenant => false;

    private IExecutionContext? Current
    {
        get
        {
            try
            {
                return accessor.Current;
            }
            catch (MissingExecutionContextException)
            {
                return null;
            }
        }
    }
}
