using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InvoiceMesh.Data.Migrations
{
    /// <inheritdoc />
    public partial class DoublesAndActions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ActionId",
                table: "InvoiceCorrection",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "DuplicateOfId",
                table: "Invoice",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Invoice_DuplicateOfId",
                table: "Invoice",
                column: "DuplicateOfId");

            // The corrections there are already: what one person wrote in the same moment was one action, so a line deleted before this version comes back in one go as well.
            migrationBuilder.Sql("""
                UPDATE "InvoiceCorrection" c SET "ActionId" = a."Id"
                FROM (SELECT "InvoiceId", "CreateDate", "UserName", gen_random_uuid() AS "Id" FROM "InvoiceCorrection" GROUP BY "InvoiceId", "CreateDate", "UserName") a
                WHERE c."InvoiceId" = a."InvoiceId" AND c."CreateDate" = a."CreateDate" AND c."UserName" IS NOT DISTINCT FROM a."UserName";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Invoice_DuplicateOfId",
                table: "Invoice");

            migrationBuilder.DropColumn(
                name: "ActionId",
                table: "InvoiceCorrection");

            migrationBuilder.DropColumn(
                name: "DuplicateOfId",
                table: "Invoice");
        }
    }
}
