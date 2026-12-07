using System;
using Microsoft.EntityFrameworkCore.Migrations;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;

#nullable disable

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures.Migrations;

/// <inheritdoc />
public partial class _20261207113442_LearnerProtection : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "learners",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                email_protected = table.Column<string>(type: "character varying(1094)", maxLength: 1094, nullable: true),
                email_hash = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                family_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                accommodation_protected = table.Column<string>(type: "character varying(2078)", maxLength: 2078, nullable: true),
                recovery_code_protected = table.Column<string>(type: "character varying(334)", maxLength: 334, nullable: true),
                data_subject_id = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                modified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                modified_by = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_learners", x => x.id);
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
            name: "ux_yaf_subject_keys_tenant_subject",
            table: "yaf_subject_keys",
            columns: new[] { "tenant_id", "subject_id" },
            unique: true,
            filter: "destroyed_at IS NULL");

        migrationBuilder.EnableYafRowLevelSecurity("learners");
        migrationBuilder.EnableYafRowLevelSecurity("yaf_subject_keys");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DisableYafRowLevelSecurity("yaf_subject_keys");
        migrationBuilder.DisableYafRowLevelSecurity("learners");

        migrationBuilder.DropTable(
            name: "learners");

        migrationBuilder.DropTable(
            name: "yaf_subject_keys");
    }
}
