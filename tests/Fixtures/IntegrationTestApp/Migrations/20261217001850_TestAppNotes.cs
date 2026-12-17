using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IntegrationTestApp.Migrations;

/// <inheritdoc />
public partial class _20261217001850_TestAppNotes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "is_archived",
            table: "note_data",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "is_archived",
            table: "note_data");
    }
}
