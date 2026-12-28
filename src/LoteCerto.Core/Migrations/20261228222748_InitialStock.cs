using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace LoteCerto.Core.Migrations
{
    /// <inheritdoc />
    public partial class InitialStock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Lots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Sku = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Product = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Batch = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Tone = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Caliber = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Location = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    TotalBoxes = table.Column<int>(type: "int", nullable: false),
                    AvailableBoxes = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lots", x => x.Id);
                    table.CheckConstraint("CK_Lots_Stock", "[TotalBoxes] > 0 AND [AvailableBoxes] BETWEEN 0 AND [TotalBoxes]");
                });

            migrationBuilder.CreateTable(
                name: "Outbox",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Payload = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    PublishedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Outbox", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Reservations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderNumber = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    Boxes = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CollectedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Reservations", x => x.Id);
                    table.CheckConstraint("CK_Reservations_Boxes", "[Boxes] > 0");
                    table.ForeignKey(
                        name: "FK_Reservations_Lots_LotId",
                        column: x => x.LotId,
                        principalTable: "Lots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PickingTasks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Location = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PickingTasks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PickingTasks_Reservations_Id",
                        column: x => x.Id,
                        principalTable: "Reservations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "Lots",
                columns: new[] { "Id", "AvailableBoxes", "Batch", "Caliber", "Location", "Product", "Sku", "Tone", "TotalBoxes" },
                values: new object[,]
                {
                    { new Guid("63000000-0000-4000-8000-000000000001"), 24, "LT-26041", "C04", "A · 02 · 03", "Urban Cinza 90 × 90", "URB-9090", "T02", 24 },
                    { new Guid("63000000-0000-4000-8000-000000000002"), 36, "LT-26058", "C04", "A · 02 · 04", "Urban Cinza 90 × 90", "URB-9090", "T03", 36 },
                    { new Guid("63000000-0000-4000-8000-000000000003"), 18, "LT-26063", "C05", "A · 03 · 01", "Urban Cinza 90 × 90", "URB-9090", "T02", 18 },
                    { new Guid("63000000-0000-4000-8000-000000000004"), 48, "LT-26055", "C03", "B · 01 · 02", "Areia Natural 60 × 60", "ARE-6060", "T01", 48 },
                    { new Guid("63000000-0000-4000-8000-000000000005"), 12, "LT-26072", "C02", "C · 04 · 01", "Terra Queimada 30 × 60", "TER-3060", "T04", 12 }
                });

            migrationBuilder.CreateIndex(
                name: "IX_Lots_Sku_Batch",
                table: "Lots",
                columns: new[] { "Sku", "Batch" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Lots_Sku_Tone_Caliber",
                table: "Lots",
                columns: new[] { "Sku", "Tone", "Caliber" });

            migrationBuilder.CreateIndex(
                name: "IX_Outbox_CreatedAt_Id",
                table: "Outbox",
                columns: new[] { "CreatedAt", "Id" },
                filter: "[PublishedAt] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Reservations_CreatedAt_Id",
                table: "Reservations",
                columns: new[] { "CreatedAt", "Id" },
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "IX_Reservations_LotId",
                table: "Reservations",
                column: "LotId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Outbox");

            migrationBuilder.DropTable(
                name: "PickingTasks");

            migrationBuilder.DropTable(
                name: "Reservations");

            migrationBuilder.DropTable(
                name: "Lots");
        }
    }
}
