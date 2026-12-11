using System;
using Microsoft.EntityFrameworkCore.Migrations;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;

#nullable disable

namespace YAF.Samples.Conference.Registrations.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261211003117_RegistrationsSessionSummaries : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "session_summaries",
            columns: table => new
            {
                session_id = table.Column<Guid>(type: "uuid", nullable: false),
                title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                capacity = table.Column<int>(type: "integer", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                modified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                modified_by = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_session_summaries", x => x.session_id);
            });

        migrationBuilder.EnableYafRowLevelSecurity("session_summaries");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DisableYafRowLevelSecurity("session_summaries");

        migrationBuilder.DropTable(
            name: "session_summaries");
    }
}
