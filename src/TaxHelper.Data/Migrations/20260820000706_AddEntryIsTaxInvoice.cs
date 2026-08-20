using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TaxHelper.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddEntryIsTaxInvoice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_tax_invoice",
                table: "entries",
                type: "boolean",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "is_tax_invoice",
                table: "entries");
        }
    }
}
