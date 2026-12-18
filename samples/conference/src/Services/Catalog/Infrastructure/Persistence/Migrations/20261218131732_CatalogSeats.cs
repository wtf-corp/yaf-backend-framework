using System;
using Microsoft.EntityFrameworkCore.Migrations;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;

#nullable disable

namespace YAF.Samples.Conference.Catalog.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261218131732_CatalogSeats : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "seats",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                registration_id = table.Column<Guid>(type: "uuid", nullable: false),
                session_id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                modified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                modified_by = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_seats", x => x.id);
                table.ForeignKey(
                    name: "FK_seats_sessions_session_id",
                    column: x => x.session_id,
                    principalTable: "sessions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_seats_session_id_registration_id",
            table: "seats",
            columns: new[] { "session_id", "registration_id" },
            unique: true);

        migrationBuilder.EnableYafRowLevelSecurity("seats");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "seats");
    }
}
