using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace YAF.Persistence.EfCore.PostgreSql.Tenancy;

/// <summary>
/// Sends the tenant settings that row-level security reads (05 §4 item 2) with the first reader command of a transaction, and again when
/// they changed: <c>SELECT set_config('yaf.tenant_ids', @…, true), set_config('yaf.bypass_rls', @…, true);</c>, with both values as
/// parameters. A query gets the statement in front of its own text, and its reader skips that statement's result; before a
/// <c>SaveChanges</c> batch it goes as a command of its own in the batch's transaction, because the provider reads the rows affected by
/// position (plan 0018, research §6, deviation 3; ADR-0036). A command outside a transaction and a command of a migration are left as they
/// are.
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
    private DbCommand? _prefixed;

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(eventData);
        if (Pending(command, eventData) is not { } settings)
        {
            return result;
        }

        if (eventData.CommandSource != CommandSource.SaveChanges)
        {
            Prefix(command, settings);
        }
        else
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
        if (Pending(command, eventData) is not { } settings)
        {
            return result;
        }

        if (eventData.CommandSource != CommandSource.SaveChanges)
        {
            Prefix(command, settings);
            return result;
        }

        var own = SettingsCommand(command, settings);
        await using (own.ConfigureAwait(false))
        {
            await own.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (ReferenceEquals(command, _prefixed))
        {
            _prefixed = null;
            result.NextResult();
        }

        return result;
    }

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        DbDataReader result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (ReferenceEquals(command, _prefixed))
        {
            _prefixed = null;
            await result.NextResultAsync(cancellationToken).ConfigureAwait(false);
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

    // The settings the command has to send, or null when it is outside a transaction, belongs to a migration or the transaction has them.
    private TenantSettings? Pending(DbCommand command, CommandEventData eventData)
    {
        if (eventData.CommandSource == CommandSource.Migrations || command.Transaction is not { } transaction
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

    // The constant statement in front of the query's own text, the values as parameters; the reader skips the statement's result.
    [SuppressMessage(
        "Security",
        "CA2100",
        Justification = "The prepended set_config statement is a constant, and the tenant values are passed as parameters, never in the text.")]
    private void Prefix(DbCommand command, TenantSettings settings)
    {
        command.CommandText = SetConfig + command.CommandText;
        AddParameters(command, settings);
        _prefixed = command;
    }

    // A command of its own on the save's connection and transaction; its text is a constant, the values are parameters.
    private static DbCommand SettingsCommand(DbCommand command, TenantSettings settings)
    {
        var own = command.Connection!.CreateCommand();
        own.Transaction = command.Transaction;
        own.CommandTimeout = command.CommandTimeout;
        own.CommandText = SetConfig;
        AddParameters(own, settings);
        return own;
    }

    private static void AddParameters(DbCommand command, TenantSettings settings)
    {
        var tenantIds = command.CreateParameter();
        tenantIds.ParameterName = TenantIdsParameter;
        tenantIds.Value = settings.TenantIds;
        command.Parameters.Add(tenantIds);
        var bypass = command.CreateParameter();
        bypass.ParameterName = BypassParameter;
        bypass.Value = settings.Bypass;
        command.Parameters.Add(bypass);
    }
}
