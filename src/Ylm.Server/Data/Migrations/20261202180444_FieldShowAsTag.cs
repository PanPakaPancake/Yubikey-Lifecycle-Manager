using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ylm.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class FieldShowAsTag : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ShowAsTag",
                table: "custom_field_overrides",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ShowAsTag",
                table: "custom_field_definitions",
                type: "boolean",
                nullable: false,
                // Vorhandene Felder erscheinen gleich als Tag; abschalten geht pro Feld.
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ShowAsTag",
                table: "custom_field_overrides");

            migrationBuilder.DropColumn(
                name: "ShowAsTag",
                table: "custom_field_definitions");
        }
    }
}
