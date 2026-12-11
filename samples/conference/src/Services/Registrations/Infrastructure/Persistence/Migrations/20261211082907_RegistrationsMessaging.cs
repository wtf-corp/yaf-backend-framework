using System;
using Microsoft.EntityFrameworkCore.Migrations;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;

#nullable disable

namespace YAF.Samples.Conference.Registrations.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261211082907_RegistrationsMessaging : Migration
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

        // The rows belong to tenants, so both tables are under the policy, as the service's own are (05 §4; 06 §4).
        migrationBuilder.EnableYafRowLevelSecurity("yaf_inbox");
        migrationBuilder.EnableYafRowLevelSecurity("yaf_inbox_dead");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DisableYafRowLevelSecurity("yaf_inbox_dead");
        migrationBuilder.DisableYafRowLevelSecurity("yaf_inbox");

        migrationBuilder.DropTable(
            name: "yaf_inbox");

        migrationBuilder.DropTable(
            name: "yaf_inbox_dead");
    }
}
