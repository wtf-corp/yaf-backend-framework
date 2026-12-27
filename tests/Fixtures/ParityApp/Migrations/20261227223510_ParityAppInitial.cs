using System;
using Microsoft.EntityFrameworkCore.Migrations;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;

#nullable disable

namespace ParityApp.Migrations;

/// <inheritdoc />
public partial class _20261227223510_ParityAppInitial : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "item_data",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                version = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                modified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                modified_by = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_item_data", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "yaf_idempotency",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                request_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                payload_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                result = table.Column<byte[]>(type: "bytea", nullable: true),
                classification = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                protected_key_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_yaf_idempotency", x => new { x.tenant_id, x.key });
            });

        migrationBuilder.CreateIndex(
            name: "ix_yaf_idempotency_expires_at",
            table: "yaf_idempotency",
            column: "expires_at");

        // An item and an idempotency key belong to their tenant (05 §4; 04 §6).
        migrationBuilder.EnableYafRowLevelSecurity("item_data");
        migrationBuilder.EnableYafRowLevelSecurity("yaf_idempotency");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DisableYafRowLevelSecurity("yaf_idempotency");
        migrationBuilder.DisableYafRowLevelSecurity("item_data");

        migrationBuilder.DropTable(
            name: "item_data");

        migrationBuilder.DropTable(
            name: "yaf_idempotency");
    }
}
