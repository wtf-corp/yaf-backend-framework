using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace YAF.Persistence.EfCore.PostgreSql.Tenancy;

/// <summary>
/// Sends the tenant settings that row-level security reads (05 §4 item 2) before a <c>SaveChanges</c> batch, as a command of its own in the
/// batch's transaction: <c>SELECT set_config('yaf.tenant_ids', @…, true), set_config('yaf.bypass_rls', @…, true);</c>, with both values
/// as parameters. They do not go in front of the batch, because the provider reads the rows affected by position (plan 0018, research §6,
/// deviation 3; ADR-0036). A batch whose transaction has the same settings already sends nothing more.
/// </summary>
/// <remarks>
/// One instance serves the contexts of one scope. It remembers the transaction it last sent the settings in and their values, and forgets
/// them when EF Core starts or is handed a transaction, since Npgsql may reuse the transaction object of a connection.
/// </remarks>
internal sealed class TransactionScopeInterceptor : DbCommandInterceptor, IDbTransactionInterceptor
{
    private const string TenantIdsParameter = "@yaf_tenant_ids";
    private const string BypassParameter = "@yaf_bypass_rls";
    private const string SetConfig =
        $"SELECT set_config('yaf.tenant_ids', {TenantIdsParameter}, true), set_config('yaf.bypass_rls', {BypassParameter}, true);";

    private (DbTransaction Transaction, TenantSettings Settings)? _sent;

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(eventData);
        if (Pending(command, eventData) is { } settings)
        {
            using var own = SettingsCommand(command, settings);
            own.ExecuteNonQuery();
        }

        return result;
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(eventData);
        if (Pending(command, eventData) is { } settings)
        {
            var own = SettingsCommand(command, settings);
            await using (own.ConfigureAwait(false))
            {
                await own.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        return result;
    }

    public DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        _sent = null;
        return result;
    }

    public ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection,
        TransactionEndEventData eventData,
        DbTransaction result,
        CancellationToken cancellationToken = default)
    {
        _sent = null;
        return ValueTask.FromResult(result);
    }

    public DbTransaction TransactionUsed(DbConnection connection, TransactionEventData eventData, DbTransaction result)
    {
        _sent = null;
        return result;
    }

    public ValueTask<DbTransaction> TransactionUsedAsync(
        DbConnection connection,
        TransactionEventData eventData,
        DbTransaction result,
        CancellationToken cancellationToken = default)
    {
        _sent = null;
        return ValueTask.FromResult(result);
    }

    // The settings to send before the command, or null when it is no save in a transaction or the transaction has them already.
    private TenantSettings? Pending(DbCommand command, CommandEventData eventData)
    {
        if (eventData.CommandSource != CommandSource.SaveChanges || command.Transaction is not { } transaction
            || eventData.Context is not { } context)
        {
            return null;
        }

        var settings = TenantSettings.Of(context.GetService<IYafDbContextServices>().TenantScope);
        if (_sent is { } sent && ReferenceEquals(sent.Transaction, transaction) && sent.Settings == settings)
        {
            return null;
        }

        _sent = (transaction, settings);
        return settings;
    }

    // A command of its own on the save's connection and transaction; its text is a constant, the values are parameters.
    private static DbCommand SettingsCommand(DbCommand command, TenantSettings settings)
    {
        var own = command.Connection!.CreateCommand();
        own.Transaction = command.Transaction;
        own.CommandTimeout = command.CommandTimeout;
        own.CommandText = SetConfig;
        var tenantIds = own.CreateParameter();
        tenantIds.ParameterName = TenantIdsParameter;
        tenantIds.Value = settings.TenantIds;
        own.Parameters.Add(tenantIds);
        var bypass = own.CreateParameter();
        bypass.ParameterName = BypassParameter;
        bypass.Value = settings.Bypass;
        own.Parameters.Add(bypass);
        return own;
    }
}
