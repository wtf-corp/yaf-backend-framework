using System;
using Microsoft.EntityFrameworkCore.Migrations;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;

#nullable disable

namespace YAF.Samples.Conference.Registrations.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261218123720_RegistrationsRegistrations : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "registrations",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                attendee_id = table.Column<Guid>(type: "uuid", nullable: false),
                session_id = table.Column<Guid>(type: "uuid", nullable: false),
                status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                reason = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                version = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                modified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                modified_by = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_registrations", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_registrations_tenant_id_session_id_status",
            table: "registrations",
            columns: new[] { "tenant_id", "session_id", "status" });

        migrationBuilder.EnableYafRowLevelSecurity("registrations");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DisableYafRowLevelSecurity("registrations");

        migrationBuilder.DropTable(
            name: "registrations");
    }
}
