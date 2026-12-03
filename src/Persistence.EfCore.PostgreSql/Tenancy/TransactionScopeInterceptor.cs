using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using YAF.Persistence.EfCore.UnitOfWork;

namespace YAF.Persistence.EfCore.PostgreSql.Tenancy;

/// <summary>
/// Sends the tenant settings that row-level security reads (05 §4 item 2) with the first command of a transaction, and again when they
/// changed, as when an elevation opens or closes:
/// <c>SELECT set_config('yaf.tenant_ids', @…, true), set_config('yaf.bypass_rls', @…, true);</c>, with both values as parameters. A query
/// gets the statement in front of its own text, and its reader skips that statement's result; a scalar command is run as such a reader and
/// returns its own first value; a non-query command gets the statement in front, which adds no rows to its count. Before a
/// <c>SaveChanges</c> batch it goes as a command of its own in the batch's transaction, because the provider reads the rows affected by
/// position (plan 0018, research §6, deviation 3; ADR-0036). A command outside a transaction gets <c>SET TRANSACTION READ ONLY;</c> and the
/// settings in front and runs in the implicit transaction of its batch, so it reads its tenant's rows and cannot write (04 §3). The first
/// command of a query transaction it was told of gets <c>SET TRANSACTION READ ONLY;</c> in front of the settings too, so the query
/// transaction sends no statement of its own. A command of a migration is left as it is.
/// </summary>
/// <remarks>
/// One instance serves the contexts of one scope. It remembers the transaction it last sent the settings in and their values, and forgets
/// them when EF Core starts or is handed a transaction, since Npgsql may reuse the transaction object of a connection, and after a rollback
/// to a savepoint, which takes back settings sent after the savepoint. It forgets the query transaction it was told of in the same way, and
/// once its first command has carried the access mode.
/// </remarks>
internal sealed class TransactionScopeInterceptor : DbCommandInterceptor, IDbTransactionInterceptor, IQueryTransactionInterceptor
{
    private const string TenantIdsParameter = "@yaf_tenant_ids";
    private const string BypassParameter = "@yaf_bypass_rls";
    private const string SetConfig =
        $"SELECT set_config('yaf.tenant_ids', {TenantIdsParameter}, true), set_config('yaf.bypass_rls', {BypassParameter}, true);";
    private const string ReadOnly = "SET TRANSACTION READ ONLY;";

    private (DbTransaction Transaction, TenantSettings Settings)? _sent;
    private DbCommand? _prefixed;
    private DbTransaction? _readOnly;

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

        if (eventData.CommandSource != CommandSource.SaveChanges || command.Transaction is null)
        {
            Prefix(command, settings);
            _prefixed = command;
        }
        else
        {
            using var own = SettingsCommand(command, settings, ReadOnlyDue(command));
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

        if (eventData.CommandSource != CommandSource.SaveChanges || command.Transaction is null)
        {
            Prefix(command, settings);
            _prefixed = command;
            return result;
        }

        var own = SettingsCommand(command, settings, ReadOnlyDue(command));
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

    // A scalar command would return the first value of the statement in front, so the interceptor runs it as a reader, skips that
    // statement's result and returns the command's own first value, as ExecuteScalar does.
    public override InterceptionResult<object> ScalarExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(eventData);
        if (Pending(command, eventData) is not { } settings)
        {
            return result;
        }

        Prefix(command, settings);
        using var reader = command.ExecuteReader();
        reader.NextResult();
        return InterceptionResult<object>.SuppressWithResult(reader.Read() ? reader.GetValue(0) : null!);
    }

    public override async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(eventData);
        if (Pending(command, eventData) is not { } settings)
        {
            return result;
        }

        Prefix(command, settings);
        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
            return InterceptionResult<object>.SuppressWithResult(
                await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? reader.GetValue(0) : null!);
        }
    }

    // A non-query command reports the rows of its own statements only: the SELECT in front counts none.
    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(eventData);
        if (Pending(command, eventData) is { } settings)
        {
            Prefix(command, settings);
        }

        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
        => ValueTask.FromResult(NonQueryExecuting(command, eventData, result));

    public void QueryTransactionStarted(DbTransaction transaction) => _readOnly = transaction;

    public DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        Forget();
        return result;
    }

    public ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection,
        TransactionEndEventData eventData,
        DbTransaction result,
        CancellationToken cancellationToken = default)
    {
        Forget();
        return ValueTask.FromResult(result);
    }

    public DbTransaction TransactionUsed(DbConnection connection, TransactionEventData eventData, DbTransaction result)
    {
        Forget();
        return result;
    }

    public ValueTask<DbTransaction> TransactionUsedAsync(
        DbConnection connection,
        TransactionEventData eventData,
        DbTransaction result,
        CancellationToken cancellationToken = default)
    {
        Forget();
        return ValueTask.FromResult(result);
    }

    // A rollback to a savepoint takes back settings sent after it, so the next command sends them again.
    public void RolledBackToSavepoint(DbTransaction transaction, TransactionEventData eventData) => _sent = null;

    public Task RolledBackToSavepointAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        CancellationToken cancellationToken = default)
    {
        _sent = null;
        return Task.CompletedTask;
    }

    private void Forget()
    {
        _sent = null;
        _readOnly = null;
    }

    // Whether the command carries the access mode in front: outside a transaction, and as the first command of a query transaction.
    private bool ReadOnlyDue(DbCommand command)
    {
        if (command.Transaction is null)
        {
            return true;
        }

        if (ReferenceEquals(command.Transaction, _readOnly))
        {
            _readOnly = null;
            return true;
        }

        return false;
    }

    // The settings the command has to send, or null when it belongs to a migration or the transaction has them. A command outside a
    // transaction always sends them: its implicit transaction ends with it.
    private TenantSettings? Pending(DbCommand command, CommandEventData eventData)
    {
        if (eventData.CommandSource == CommandSource.Migrations || eventData.Context is not { } context)
        {
            return null;
        }

        var settings = TenantSettings.Of(context.GetService<IYafDbContextServices>().TenantScope);
        if (command.Transaction is not { } transaction)
        {
            return settings;
        }

        if (_sent is { } sent && ReferenceEquals(sent.Transaction, transaction) && sent.Settings == settings)
        {
            return null;
        }

        _sent = (transaction, settings);
        return settings;
    }

    // The constant statements in front of the command's own text, the values as parameters; the access mode first where it is due.
    [SuppressMessage(
        "Security",
        "CA2100",
        Justification = "The prepended set_config statement is a constant, and the tenant values are passed as parameters, never in the text.")]
    private void Prefix(DbCommand command, TenantSettings settings)
    {
        command.CommandText = (ReadOnlyDue(command) ? ReadOnly + SetConfig : SetConfig) + command.CommandText;
        AddParameters(command, settings);
    }

    // A command of its own on the save's connection and transaction, with the access mode first when it is due; its text is a constant, the
    // values are parameters.
    private static DbCommand SettingsCommand(DbCommand command, TenantSettings settings, bool readOnly)
    {
        var own = command.Connection!.CreateCommand();
        own.Transaction = command.Transaction;
        own.CommandTimeout = command.CommandTimeout;
        if (readOnly)
        {
            own.CommandText = ReadOnly + SetConfig;
        }
        else
        {
            own.CommandText = SetConfig;
        }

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
