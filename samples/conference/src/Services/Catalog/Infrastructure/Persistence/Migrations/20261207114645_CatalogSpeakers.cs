using System;
using Microsoft.EntityFrameworkCore.Migrations;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;

#nullable disable

namespace YAF.Samples.Conference.Catalog.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261207114645_CatalogSpeakers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "speakers",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                email_protected = table.Column<string>(type: "character varying(1094)", maxLength: 1094, nullable: true),
                email_hash = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                given_name_protected = table.Column<string>(type: "character varying(478)", maxLength: 478, nullable: true),
                family_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                data_subject_id = table.Column<Guid>(type: "uuid", nullable: false),
                session_id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                modified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                modified_by = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_speakers", x => x.id);
                table.ForeignKey(
                    name: "FK_speakers_sessions_session_id",
                    column: x => x.session_id,
                    principalTable: "sessions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "yaf_subject_keys",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                subject_id = table.Column<Guid>(type: "uuid", nullable: false),
                wrapped_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                destroyed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_yaf_subject_keys", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_speakers_session_id",
            table: "speakers",
            column: "session_id");

        migrationBuilder.CreateIndex(
            name: "ux_yaf_subject_keys_tenant_subject",
            table: "yaf_subject_keys",
            columns: new[] { "tenant_id", "subject_id" },
            unique: true,
            filter: "destroyed_at IS NULL");

        migrationBuilder.EnableYafRowLevelSecurity("speakers");
        migrationBuilder.EnableYafRowLevelSecurity("yaf_subject_keys");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "speakers");

        migrationBuilder.DropTable(
            name: "yaf_subject_keys");
    }
}
