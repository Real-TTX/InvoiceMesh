using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace InvoiceMesh.Data.Migrations
{
    /// <inheritdoc />
    public partial class MailFiling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FileFolder",
                table: "IntakeSource",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FilingAttempts",
                table: "IntakeSource",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "FilingNextDate",
                table: "IntakeSource",
                type: "timestamp with time zone",
                nullable: true);

            // Nothing has been refused yet: that is the state of every mailbox that is there already.
            migrationBuilder.AddColumn<bool>(
                name: "FilingOk",
                table: "IntakeSource",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "FilingStatus",
                table: "IntakeSource",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MailFiling",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    IntakeSourceId = table.Column<long>(type: "bigint", nullable: false),
                    InvoiceId = table.Column<long>(type: "bigint", nullable: false),
                    MailId = table.Column<long>(type: "bigint", nullable: false),
                    Sender = table.Column<string>(type: "text", nullable: true),
                    Subject = table.Column<string>(type: "text", nullable: true),
                    SentDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CoveredById = table.Column<long>(type: "bigint", nullable: true),
                    PairedDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    FiledDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    GeneratedFileId = table.Column<long>(type: "bigint", nullable: true),
                    FileHash = table.Column<string>(type: "text", nullable: true),
                    PendingHash = table.Column<string>(type: "text", nullable: true),
                    SeenDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    NextTryDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Message = table.Column<string>(type: "text", nullable: true),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MailFiling", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MailFiling_IntakeSource_IntakeSourceId",
                        column: x => x.IntakeSourceId,
                        principalTable: "IntakeSource",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MailFiling_Invoice_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "Invoice",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MailFiling_IntakeSourceId_InvoiceId",
                table: "MailFiling",
                columns: new[] { "IntakeSourceId", "InvoiceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MailFiling_InvoiceId",
                table: "MailFiling",
                column: "InvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_MailFiling_MailId",
                table: "MailFiling",
                column: "MailId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MailFiling");

            migrationBuilder.DropColumn(
                name: "FileFolder",
                table: "IntakeSource");

            migrationBuilder.DropColumn(
                name: "FilingAttempts",
                table: "IntakeSource");

            migrationBuilder.DropColumn(
                name: "FilingNextDate",
                table: "IntakeSource");

            migrationBuilder.DropColumn(
                name: "FilingOk",
                table: "IntakeSource");

            migrationBuilder.DropColumn(
                name: "FilingStatus",
                table: "IntakeSource");
        }
    }
}
