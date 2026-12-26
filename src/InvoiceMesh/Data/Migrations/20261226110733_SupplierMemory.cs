using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace InvoiceMesh.Data.Migrations
{
    /// <inheritdoc />
    public partial class SupplierMemory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FilledFor",
                table: "InvoiceCorrection",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "FilledFromId",
                table: "InvoiceCorrection",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Supplier",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    NameKey = table.Column<string>(type: "text", nullable: true),
                    VatId = table.Column<string>(type: "text", nullable: true),
                    TaxNumber = table.Column<string>(type: "text", nullable: true),
                    PostCode = table.Column<string>(type: "text", nullable: true),
                    Accounts = table.Column<string>(type: "text", nullable: true),
                    FillsIn = table.Column<bool>(type: "boolean", nullable: false),
                    IsPending = table.Column<bool>(type: "boolean", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Supplier", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SupplierValue",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SupplierId = table.Column<long>(type: "bigint", nullable: false),
                    Term = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    BuyerKey = table.Column<string>(type: "text", nullable: true),
                    BuyerName = table.Column<string>(type: "text", nullable: true),
                    Value = table.Column<string>(type: "text", nullable: true),
                    IsCertain = table.Column<bool>(type: "boolean", nullable: false),
                    InvoiceId = table.Column<long>(type: "bigint", nullable: true),
                    PreviousValue = table.Column<string>(type: "text", nullable: true),
                    PreviousInvoiceId = table.Column<long>(type: "bigint", nullable: true),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierValue", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupplierValue_Invoice_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "Invoice",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_SupplierValue_Supplier_SupplierId",
                        column: x => x.SupplierId,
                        principalTable: "Supplier",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceCorrection_FilledFromId",
                table: "InvoiceCorrection",
                column: "FilledFromId");

            migrationBuilder.CreateIndex(
                name: "IX_Supplier_NameKey",
                table: "Supplier",
                column: "NameKey");

            migrationBuilder.CreateIndex(
                name: "IX_Supplier_TaxNumber",
                table: "Supplier",
                column: "TaxNumber");

            migrationBuilder.CreateIndex(
                name: "IX_Supplier_VatId",
                table: "Supplier",
                column: "VatId");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierValue_InvoiceId",
                table: "SupplierValue",
                column: "InvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_SupplierValue_SupplierId_Term_BuyerKey",
                table: "SupplierValue",
                columns: new[] { "SupplierId", "Term", "BuyerKey" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SupplierValue");

            migrationBuilder.DropTable(
                name: "Supplier");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceCorrection_FilledFromId",
                table: "InvoiceCorrection");

            migrationBuilder.DropColumn(
                name: "FilledFor",
                table: "InvoiceCorrection");

            migrationBuilder.DropColumn(
                name: "FilledFromId",
                table: "InvoiceCorrection");
        }
    }
}
