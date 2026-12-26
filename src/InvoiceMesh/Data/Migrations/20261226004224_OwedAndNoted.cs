using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InvoiceMesh.Data.Migrations
{
    /// <inheritdoc />
    public partial class OwedAndNoted : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "NotedDate",
                table: "IntakeItem",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<List<long>>(
                name: "LeftOutIds",
                table: "ExportProfile",
                type: "bigint[]",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "NotedDate",
                table: "IntakeItem");

            migrationBuilder.DropColumn(
                name: "LeftOutIds",
                table: "ExportProfile");
        }
    }
}
