using System;
using Microsoft.EntityFrameworkCore.Migrations;
using YAF.Persistence.EfCore.PostgreSql.Audit;

#nullable disable

namespace YAF.Samples.Conference.Catalog.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261208122147_CatalogSecurityEvents : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "yaf_security_events",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                severity = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: true),
                actor = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                initiator = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                origin = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                client_address = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: true),
                correlation_id = table.Column<Guid>(type: "uuid", nullable: true),
                trace_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                resource = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                data = table.Column<string>(type: "jsonb", maxLength: 1048576, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_yaf_security_events", x => new { x.id, x.occurred_at });
            });

        // Partitioned by month (05 §7, §8). The table is shared across tenants and gets no row-level security policy (09 §8).
        migrationBuilder.PartitionYafTableByMonth("yaf_security_events", "occurred_at");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "yaf_security_events");
    }
}
