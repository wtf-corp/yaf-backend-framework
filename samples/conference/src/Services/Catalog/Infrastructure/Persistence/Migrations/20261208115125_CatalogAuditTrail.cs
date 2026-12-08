using System;
using Microsoft.EntityFrameworkCore.Migrations;
using YAF.Persistence.EfCore.PostgreSql.Audit;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;

#nullable disable

namespace YAF.Samples.Conference.Catalog.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261208115125_CatalogAuditTrail : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "yaf_audit",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                actor = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                initiator = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                origin = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                correlation_id = table.Column<Guid>(type: "uuid", nullable: false),
                trace_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                entity = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                operation = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                changes = table.Column<string>(type: "jsonb", maxLength: 1048576, nullable: false),
                xact_id = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "pg_current_xact_id()::text::bigint")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_yaf_audit", x => new { x.id, x.occurred_at });
            });

        migrationBuilder.CreateTable(
            name: "yaf_audit_anchor",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                sequence = table.Column<long>(type: "bigint", nullable: false),
                hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                anchored_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_yaf_audit_anchor", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "yaf_audit_checkpoints",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                month = table.Column<DateOnly>(type: "date", nullable: false),
                last_sequence = table.Column<long>(type: "bigint", nullable: false),
                last_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                row_count = table.Column<long>(type: "bigint", nullable: false),
                key_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                signature = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_yaf_audit_checkpoints", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "yaf_audit_seals",
            columns: table => new
            {
                audit_id = table.Column<Guid>(type: "uuid", nullable: false),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                sequence = table.Column<long>(type: "bigint", nullable: false),
                prev_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_yaf_audit_seals", x => new { x.audit_id, x.occurred_at });
            });

        // Partitioned by month before the policy is added, which the rebuilt table would not keep (05 §7).
        migrationBuilder.PartitionYafTableByMonth("yaf_audit", "occurred_at");
        migrationBuilder.PartitionYafTableByMonth("yaf_audit_seals", "occurred_at");

        migrationBuilder.EnableYafRowLevelSecurity("yaf_audit");
        migrationBuilder.EnableYafRowLevelSecurity("yaf_audit_seals");
        migrationBuilder.EnableYafRowLevelSecurity("yaf_audit_checkpoints");
        migrationBuilder.EnableYafRowLevelSecurity("yaf_audit_anchor");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DisableYafRowLevelSecurity("yaf_audit_anchor");
        migrationBuilder.DisableYafRowLevelSecurity("yaf_audit_checkpoints");
        migrationBuilder.DisableYafRowLevelSecurity("yaf_audit_seals");
        migrationBuilder.DisableYafRowLevelSecurity("yaf_audit");

        migrationBuilder.DropTable(
            name: "yaf_audit");

        migrationBuilder.DropTable(
            name: "yaf_audit_anchor");

        migrationBuilder.DropTable(
            name: "yaf_audit_checkpoints");

        migrationBuilder.DropTable(
            name: "yaf_audit_seals");
    }
}
