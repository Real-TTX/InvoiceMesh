using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace InvoiceMesh.Data.Migrations
{
    /// <inheritdoc />
    public partial class Exchange : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "CoveredUntil",
                table: "ExportPlan",
                newName: "SinceDate");

            migrationBuilder.AddColumn<DateTime>(
                name: "LastExportDate",
                table: "ExportProfile",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ExportDelivery",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ExportPlanId = table.Column<long>(type: "bigint", nullable: false),
                    InvoiceId = table.Column<long>(type: "bigint", nullable: false),
                    RevisionId = table.Column<long>(type: "bigint", nullable: true),
                    DataHash = table.Column<string>(type: "text", nullable: true),
                    DeliveredDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExportDelivery", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExportDelivery_ExportPlan_ExportPlanId",
                        column: x => x.ExportPlanId,
                        principalTable: "ExportPlan",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ExportDelivery_Invoice_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "Invoice",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ExportPlanRun",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ExportPlanId = table.Column<long>(type: "bigint", nullable: false),
                    StartedDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsManual = table.Column<bool>(type: "boolean", nullable: false),
                    Ok = table.Column<bool>(type: "boolean", nullable: false),
                    Message = table.Column<string>(type: "text", nullable: false),
                    Count = table.Column<int>(type: "integer", nullable: false),
                    ChangedCount = table.Column<int>(type: "integer", nullable: false),
                    InvalidCount = table.Column<int>(type: "integer", nullable: false),
                    FileName = table.Column<string>(type: "text", nullable: true),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExportPlanRun", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExportPlanRun_ExportPlan_ExportPlanId",
                        column: x => x.ExportPlanId,
                        principalTable: "ExportPlan",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "IntakeItem",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    IntakeSourceId = table.Column<long>(type: "bigint", nullable: false),
                    ItemKey = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Origin = table.Column<string>(type: "text", nullable: true),
                    SeenDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Message = table.Column<string>(type: "text", nullable: true),
                    DocumentCount = table.Column<int>(type: "integer", nullable: false),
                    InvoiceId = table.Column<long>(type: "bigint", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    CreateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreateUserId = table.Column<long>(type: "bigint", nullable: true),
                    UpdateDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateUserId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IntakeItem", x => x.Id);
                    table.ForeignKey(
                        name: "FK_IntakeItem_IntakeSource_IntakeSourceId",
                        column: x => x.IntakeSourceId,
                        principalTable: "IntakeSource",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_IntakeItem_Invoice_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "Invoice",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExportDelivery_ExportPlanId_InvoiceId",
                table: "ExportDelivery",
                columns: new[] { "ExportPlanId", "InvoiceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExportDelivery_InvoiceId",
                table: "ExportDelivery",
                column: "InvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_ExportPlanRun_ExportPlanId_StartedDate",
                table: "ExportPlanRun",
                columns: new[] { "ExportPlanId", "StartedDate" });

            migrationBuilder.CreateIndex(
                name: "IX_IntakeItem_IntakeSourceId_ItemKey",
                table: "IntakeItem",
                columns: new[] { "IntakeSourceId", "ItemKey" });

            migrationBuilder.CreateIndex(
                name: "IX_IntakeItem_IntakeSourceId_SeenDate",
                table: "IntakeItem",
                columns: new[] { "IntakeSourceId", "SeenDate" });

            migrationBuilder.CreateIndex(
                name: "IX_IntakeItem_InvoiceId",
                table: "IntakeItem",
                column: "InvoiceId");

            // What the plans have delivered so far was only known as "everything processed up to CoveredUntil" (now SinceDate). It is written down per document, with
            // the revision of that moment, so that nothing is delivered twice and a document corrected since comes again. Documents that were invalid then were left
            // out by the plan: they stay out of the list and come when they are valid.
            migrationBuilder.Sql("""
                INSERT INTO "ExportDelivery" ("ExportPlanId", "InvoiceId", "RevisionId", "DataHash", "DeliveredDate", "CreateDate", "UpdateDate")
                SELECT p."Id", i."Id", COALESCE(r."Id", i."CurrentRevisionId"), NULL, p."SinceDate", now(), now()
                FROM "ExportPlan" p
                JOIN "Invoice" i ON i."ProcessingStatus" = 'Processed' AND i."ProcessedDate" <= p."SinceDate" AND i."ProcessedDate" > p."CreateDate" - make_interval(days => p."Days")
                LEFT JOIN LATERAL (SELECT x."Id" FROM "InvoiceRevision" x WHERE x."InvoiceId" = i."Id" AND x."CreateDate" <= p."SinceDate" ORDER BY x."Id" DESC LIMIT 1) r ON TRUE
                LEFT JOIN LATERAL (SELECT v."Status" FROM "InvoiceValidation" v WHERE v."InvoiceId" = i."Id" AND v."CreateDate" <= p."SinceDate" ORDER BY v."Id" DESC LIMIT 1) v ON TRUE
                WHERE p."Selection" = 'New' AND p."SinceDate" IS NOT NULL AND NOT (p."OnlyValid" AND COALESCE(v."Status", '') = 'Invalid');

                UPDATE "ExportPlan" SET "SinceDate" = "CreateDate" - make_interval(days => "Days") WHERE "Selection" = 'New' AND "SinceDate" IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""UPDATE "ExportPlan" SET "SinceDate" = "LastRunDate" WHERE "SinceDate" IS NOT NULL AND "LastRunDate" IS NOT NULL;""");

            migrationBuilder.DropTable(
                name: "ExportDelivery");

            migrationBuilder.DropTable(
                name: "ExportPlanRun");

            migrationBuilder.DropTable(
                name: "IntakeItem");

            migrationBuilder.DropColumn(
                name: "LastExportDate",
                table: "ExportProfile");

            migrationBuilder.RenameColumn(
                name: "SinceDate",
                table: "ExportPlan",
                newName: "CoveredUntil");
        }
    }
}
