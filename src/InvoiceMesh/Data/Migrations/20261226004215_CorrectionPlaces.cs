using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InvoiceMesh.Data.Migrations
{
    /// <inheritdoc />
    public partial class CorrectionPlaces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Ended",
                table: "InvoiceCorrection",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Place",
                table: "InvoiceCorrection",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "CorrectionId",
                table: "GeneratedFile",
                type: "bigint",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Ended",
                table: "InvoiceCorrection");

            migrationBuilder.DropColumn(
                name: "Place",
                table: "InvoiceCorrection");

            migrationBuilder.DropColumn(
                name: "CorrectionId",
                table: "GeneratedFile");
        }
    }
}
