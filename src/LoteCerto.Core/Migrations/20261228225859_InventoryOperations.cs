using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LoteCerto.Core.Migrations
{
    /// <inheritdoc />
    public partial class InventoryOperations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CancelledAt",
                table: "Reservations",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CreatedAt",
                table: "Lots",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OpeningBoxes",
                table: "Lots",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Receipts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Boxes = table.Column<int>(type: "int", nullable: false),
                    Reference = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Receipts", x => x.Id);
                    table.CheckConstraint("CK_Receipts_Boxes", "[Boxes] > 0");
                    table.ForeignKey(
                        name: "FK_Receipts_Lots_LotId",
                        column: x => x.LotId,
                        principalTable: "Lots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "Lots",
                keyColumn: "Id",
                keyValue: new Guid("63000000-0000-4000-8000-000000000001"),
                columns: new[] { "CreatedAt", "OpeningBoxes" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "Lots",
                keyColumn: "Id",
                keyValue: new Guid("63000000-0000-4000-8000-000000000002"),
                columns: new[] { "CreatedAt", "OpeningBoxes" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "Lots",
                keyColumn: "Id",
                keyValue: new Guid("63000000-0000-4000-8000-000000000003"),
                columns: new[] { "CreatedAt", "OpeningBoxes" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "Lots",
                keyColumn: "Id",
                keyValue: new Guid("63000000-0000-4000-8000-000000000004"),
                columns: new[] { "CreatedAt", "OpeningBoxes" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "Lots",
                keyColumn: "Id",
                keyValue: new Guid("63000000-0000-4000-8000-000000000005"),
                columns: new[] { "CreatedAt", "OpeningBoxes" },
                values: new object[] { null, null });

            migrationBuilder.CreateIndex(
                name: "IX_Receipts_LotId_CreatedAt",
                table: "Receipts",
                columns: new[] { "LotId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Receipts");

            migrationBuilder.DropColumn(
                name: "CancelledAt",
                table: "Reservations");

            migrationBuilder.DropColumn(
                name: "CreatedAt",
                table: "Lots");

            migrationBuilder.DropColumn(
                name: "OpeningBoxes",
                table: "Lots");
        }
    }
}
