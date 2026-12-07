using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using YAF.Persistence.EfCore.Audit;

namespace YAF.Persistence.EfCore.PostgreSql.Audit;

/// <summary>
/// Gives <c>yaf_audit.xact_id</c> the database default of the writing transaction's id (05 §7, Q7; research §2): the sealer's commit-safe
/// order. The id is a 64-bit <c>xid8</c>, which never wraps; it is stored as <c>bigint</c> through its decimal text. The database fills the
/// column on insert and EF Core reads it back.
/// </summary>
internal sealed class AuditPostgresConventions : IModelFinalizingConvention
{
    /// <summary>The default of <c>xact_id</c>: the current transaction's id, assigned by this call if the transaction had none.</summary>
    internal const string TransactionIdSql = "pg_current_xact_id()::text::bigint";

    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        if (modelBuilder.Metadata.FindEntityType(typeof(AuditRow))?.FindProperty(nameof(AuditRow.XactId)) is not { } transactionId)
        {
            return;
        }

        transactionId.Builder.HasDefaultValueSql(TransactionIdSql);
        transactionId.Builder.ValueGenerated(ValueGenerated.OnAdd);
    }
}
