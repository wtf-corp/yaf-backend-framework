using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures.Migrations;

/// <inheritdoc />
public partial class _20261216155558_CourseLeases : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // A lease holds no tenant's data, so the table gets no policy (05 §2; plan 0032).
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
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "yaf_leases");
    }
}
