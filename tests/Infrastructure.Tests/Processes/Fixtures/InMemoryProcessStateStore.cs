using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Infrastructure.Processes;

namespace Infrastructure.Tests.Processes.Fixtures;

// The process state store of one scope over the rows a test shares between scopes (04 §9): it reaches only the tenant of the scope's context,
// and Save raises the version. A change is written at once, not at a commit, so that what a failed handler saved would be seen.
internal sealed class InMemoryProcessStateStore(
    Dictionary<(TenantId? Tenant, string Type, string Key), StoredProcess> rows, IExecutionContextAccessor accessor) : IProcessStateStore
{
    public ValueTask<StoredProcess?> LoadForUpdateAsync(string type, string key, CancellationToken ct) =>
        ValueTask.FromResult(rows.GetValueOrDefault((accessor.Current.TenantId, type, key)));

    public async ValueTask<(StoredProcess Process, bool Created)> CreateForUpdateAsync(string type, string key, CancellationToken ct) =>
        await LoadForUpdateAsync(type, key, ct).ConfigureAwait(false) is { } existing
            ? (existing, false)
            : (new StoredProcess(type, key, "{}", StoredProcess.Active, Version: 0), true);

    public void Save(StoredProcess process)
    {
        ArgumentNullException.ThrowIfNull(process);
        rows[(accessor.Current.TenantId, process.Type, process.Key)] =
            new StoredProcess(process.Type, process.Key, process.Data, process.Status, process.Version + 1);
    }
}
