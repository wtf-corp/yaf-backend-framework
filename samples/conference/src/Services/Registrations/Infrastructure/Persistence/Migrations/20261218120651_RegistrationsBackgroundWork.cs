using System;
using Microsoft.EntityFrameworkCore.Migrations;
using YAF.Persistence.EfCore.PostgreSql.Audit;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;

#nullable disable

namespace YAF.Samples.Conference.Registrations.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261218120651_RegistrationsBackgroundWork : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "yaf_business_events",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                subject_id = table.Column<Guid>(type: "uuid", nullable: true),
                data = table.Column<string>(type: "jsonb", maxLength: 1048576, nullable: false),
                actor = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                initiator = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                origin = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                correlation_id = table.Column<Guid>(type: "uuid", nullable: false),
                trace_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_yaf_business_events", x => new { x.id, x.occurred_at });
            });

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

        migrationBuilder.CreateTable(
            name: "yaf_outbox",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                partition_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                envelope = table.Column<string>(type: "jsonb", maxLength: 1048576, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                not_before = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                attempts = table.Column<int>(type: "integer", nullable: false),
                last_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                claimed_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                claimed_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                parked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                discarded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_yaf_outbox", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "yaf_process_state",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                process_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                correlation_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                data = table.Column<string>(type: "jsonb", maxLength: 1048576, nullable: false),
                status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                version = table.Column<int>(type: "integer", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_yaf_process_state", x => x.id);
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

        migrationBuilder.CreateIndex(
            name: "ix_yaf_outbox_claim",
            table: "yaf_outbox",
            columns: new[] { "published_at", "not_before", "id" },
            filter: "published_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_yaf_outbox_partition_key",
            table: "yaf_outbox",
            column: "partition_key",
            filter: "published_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_yaf_process_state_key",
            table: "yaf_process_state",
            columns: new[] { "tenant_id", "process_type", "correlation_key" },
            unique: true);

        // Partitioned by month before the policy is added, which the rebuilt table would not keep (05 §7, §8).
        migrationBuilder.PartitionYafTableByMonth("yaf_business_events", "occurred_at");

        // The business events, the outbox, a job and a process belong to their tenant (05 §4; 06 §3; 07 §1; 04 §9). yaf_cron_occurrences and
        // yaf_leases hold no tenant's data and get no policy.
        migrationBuilder.EnableYafRowLevelSecurity("yaf_business_events");
        migrationBuilder.EnableYafRowLevelSecurity("yaf_outbox");
        migrationBuilder.EnableYafRowLevelSecurity("yaf_jobs");
        migrationBuilder.EnableYafRowLevelSecurity("yaf_process_state");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DisableYafRowLevelSecurity("yaf_process_state");
        migrationBuilder.DisableYafRowLevelSecurity("yaf_jobs");
        migrationBuilder.DisableYafRowLevelSecurity("yaf_outbox");
        migrationBuilder.DisableYafRowLevelSecurity("yaf_business_events");

        migrationBuilder.DropTable(
            name: "yaf_business_events");

        migrationBuilder.DropTable(
            name: "yaf_cron_occurrences");

        migrationBuilder.DropTable(
            name: "yaf_jobs");

        migrationBuilder.DropTable(
            name: "yaf_leases");

        migrationBuilder.DropTable(
            name: "yaf_outbox");

        migrationBuilder.DropTable(
            name: "yaf_process_state");
    }
}
