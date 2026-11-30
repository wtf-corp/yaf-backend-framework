using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures.Migrations;

/// <inheritdoc />
public partial class _20261130100624_InitialTestModel : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "courses",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                capacity = table.Column<int>(type: "integer", nullable: false),
                waitlist = table.Column<int>(type: "integer", nullable: true),
                track = table.Column<Guid>(type: "uuid", nullable: false),
                previous_track = table.Column<Guid>(type: "uuid", nullable: true),
                status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                previous_status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                format = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                alternative_format = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                settlement_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                contact = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                deputy_contact = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                discount = table.Column<decimal>(type: "numeric", nullable: false),
                early_discount = table.Column<decimal>(type: "numeric", nullable: true),
                deposit_amount = table.Column<decimal>(type: "numeric", nullable: true),
                deposit_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                enrolment_end = table.Column<DateOnly>(type: "date", nullable: false),
                enrolment_start = table.Column<DateOnly>(type: "date", nullable: false),
                holiday_end = table.Column<DateOnly>(type: "date", nullable: true),
                holiday_start = table.Column<DateOnly>(type: "date", nullable: true),
                price_amount = table.Column<decimal>(type: "numeric", nullable: false),
                price_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                rehearsal_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                rehearsal_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                schedule_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                schedule_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                version = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                modified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                modified_by = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_courses", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "lessons",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                topic = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                course_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                modified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                modified_by = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_lessons", x => x.id);
                table.ForeignKey(
                    name: "FK_lessons_courses_course_id",
                    column: x => x.course_id,
                    principalTable: "courses",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_lessons_course_id",
            table: "lessons",
            column: "course_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "lessons");

        migrationBuilder.DropTable(
            name: "courses");
    }
}
