using System;
using Microsoft.EntityFrameworkCore.Migrations;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;

#nullable disable

namespace YAF.Samples.Conference.Catalog.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261218120424_CatalogBackgroundWork : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "yaf_cron_occurrences",
            columns: table => new
            {
                job_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                scheduled_for = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                job_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_yaf_cron_occurrences", x => new { x.job_name, x.scheduled_for });
            });

        migrationBuilder.CreateTable(
            name: "yaf_inbox",
            columns: table => new
            {
                consumer = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                message_id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                handled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_yaf_inbox", x => new { x.consumer, x.message_id });
            });

        migrationBuilder.CreateTable(
            name: "yaf_inbox_dead",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                consumer = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                message_id = table.Column<Guid>(type: "uuid", nullable: true),
                type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                envelope = table.Column<string>(type: "text", maxLength: 1048576, nullable: false),
                delivery_count = table.Column<int>(type: "integer", nullable: false),
                dead_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_yaf_inbox_dead", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "yaf_jobs",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: true),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                queue = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                payload = table.Column<string>(type: "jsonb", maxLength: 1048576, nullable: false),
                initiator = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                correlation_id = table.Column<Guid>(type: "uuid", nullable: false),
                trace_parent = table.Column<string>(type: "character varying(55)", maxLength: 55, nullable: true),
                not_before = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                attempts = table.Column<int>(type: "integer", nullable: false),
                max_attempts = table.Column<int>(type: "integer", nullable: false),
                claim_no = table.Column<int>(type: "integer", nullable: false),
                timeout = table.Column<TimeSpan>(type: "interval", nullable: true),
                claimed_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                claimed_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                dedup_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_yaf_jobs", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "yaf_leases",
            columns: table => new
            {
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                holder = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                renewed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_yaf_leases", x => x.name);
            });

        migrationBuilder.CreateIndex(
            name: "ix_yaf_jobs_claim",
            table: "yaf_jobs",
            columns: new[] { "queue", "not_before", "id" },
            filter: "status = 'pending'");

        migrationBuilder.CreateIndex(
            name: "ix_yaf_jobs_dedup",
            table: "yaf_jobs",
            columns: new[] { "tenant_id", "name", "dedup_key" },
            unique: true,
            filter: "status IN ('pending', 'running') AND dedup_key IS NOT NULL")
            .Annotation("Npgsql:NullsDistinct", false);

        migrationBuilder.CreateIndex(
            name: "ix_yaf_jobs_expired_claim",
            table: "yaf_jobs",
            columns: new[] { "queue", "claimed_until" },
            filter: "status = 'running'");

        // A handled or dead-lettered message and a job belong to their tenant, so these tables are under the policy, as the service's own
        // are (05 §4; 06 §4; plan 0032, deviation 2). yaf_cron_occurrences and yaf_leases hold no tenant's data and get no policy.
        migrationBuilder.EnableYafRowLevelSecurity("yaf_inbox");
        migrationBuilder.EnableYafRowLevelSecurity("yaf_inbox_dead");
        migrationBuilder.EnableYafRowLevelSecurity("yaf_jobs");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DisableYafRowLevelSecurity("yaf_jobs");
        migrationBuilder.DisableYafRowLevelSecurity("yaf_inbox_dead");
        migrationBuilder.DisableYafRowLevelSecurity("yaf_inbox");

        migrationBuilder.DropTable(
            name: "yaf_cron_occurrences");

        migrationBuilder.DropTable(
            name: "yaf_inbox");

        migrationBuilder.DropTable(
            name: "yaf_inbox_dead");

        migrationBuilder.DropTable(
            name: "yaf_jobs");

        migrationBuilder.DropTable(
            name: "yaf_leases");
    }
}
