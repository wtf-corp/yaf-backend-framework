using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace YAF.Samples.Conference.Catalog.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261130163315_InitialCatalog : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "sessions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                capacity = table.Column<int>(type: "integer", nullable: false),
                status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                format = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                price_amount = table.Column<decimal>(type: "numeric", nullable: false),
                price_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                schedule_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                schedule_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                version = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                modified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                modified_by = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sessions", x => x.id);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "sessions");
    }
}
