using System;
using Microsoft.EntityFrameworkCore.Migrations;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;

#nullable disable

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures.Migrations;

/// <inheritdoc />
public partial class _20261216153100_CourseProcessState : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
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
            name: "ix_yaf_process_state_key",
            table: "yaf_process_state",
            columns: new[] { "tenant_id", "process_type", "correlation_key" },
            unique: true);

        // A process belongs to its tenant (05 §4; 04 §9).
        migrationBuilder.EnableYafRowLevelSecurity("yaf_process_state");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DisableYafRowLevelSecurity("yaf_process_state");

        migrationBuilder.DropTable(
            name: "yaf_process_state");
    }
}
