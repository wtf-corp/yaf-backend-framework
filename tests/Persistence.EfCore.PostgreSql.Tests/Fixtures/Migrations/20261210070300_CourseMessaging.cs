using System;
using Microsoft.EntityFrameworkCore.Migrations;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;

#nullable disable

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures.Migrations;

/// <inheritdoc />
public partial class _20261210070300_CourseMessaging : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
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

        // The rows belong to tenants, so the three tables are under the policy, as the tables of the context are (05 §4, §11).
        migrationBuilder.EnableYafRowLevelSecurity("yaf_inbox");
        migrationBuilder.EnableYafRowLevelSecurity("yaf_inbox_dead");
        migrationBuilder.EnableYafRowLevelSecurity("yaf_outbox");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DisableYafRowLevelSecurity("yaf_outbox");
        migrationBuilder.DisableYafRowLevelSecurity("yaf_inbox_dead");
        migrationBuilder.DisableYafRowLevelSecurity("yaf_inbox");

        migrationBuilder.DropTable(
            name: "yaf_inbox");

        migrationBuilder.DropTable(
            name: "yaf_inbox_dead");

        migrationBuilder.DropTable(
            name: "yaf_outbox");
    }
}
