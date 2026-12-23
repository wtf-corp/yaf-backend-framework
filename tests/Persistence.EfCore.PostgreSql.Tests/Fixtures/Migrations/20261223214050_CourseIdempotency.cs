using System;
using Microsoft.EntityFrameworkCore.Migrations;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;

#nullable disable

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures.Migrations;

/// <inheritdoc />
public partial class _20261223214050_CourseIdempotency : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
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

        // An idempotency key belongs to its tenant (05 §4; 04 §6).
        migrationBuilder.EnableYafRowLevelSecurity("yaf_idempotency");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DisableYafRowLevelSecurity("yaf_idempotency");

        migrationBuilder.DropTable(
            name: "yaf_idempotency");
    }
}
