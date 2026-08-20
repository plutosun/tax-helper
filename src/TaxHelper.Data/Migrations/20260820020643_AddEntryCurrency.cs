using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxHelper.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEntryCurrency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "currency",
                table: "entries",
                type: "character varying(3)",
                maxLength: 3,
                nullable: false,
                defaultValue: "AUD");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "currency",
                table: "entries");
        }
    }
}
