using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LoteCerto.Core.Migrations
{
    /// <inheritdoc />
    public partial class OperatorAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CancelledBy",
                table: "Reservations",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CollectedBy",
                table: "Reservations",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReservedBy",
                table: "Reservations",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReceivedBy",
                table: "Receipts",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CreatedBy",
                table: "Lots",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.UpdateData(
                table: "Lots",
                keyColumn: "Id",
                keyValue: new Guid("63000000-0000-4000-8000-000000000001"),
                column: "CreatedBy",
                value: null);

            migrationBuilder.UpdateData(
                table: "Lots",
                keyColumn: "Id",
                keyValue: new Guid("63000000-0000-4000-8000-000000000002"),
                column: "CreatedBy",
                value: null);

            migrationBuilder.UpdateData(
                table: "Lots",
                keyColumn: "Id",
                keyValue: new Guid("63000000-0000-4000-8000-000000000003"),
                column: "CreatedBy",
                value: null);

            migrationBuilder.UpdateData(
                table: "Lots",
                keyColumn: "Id",
                keyValue: new Guid("63000000-0000-4000-8000-000000000004"),
                column: "CreatedBy",
                value: null);

            migrationBuilder.UpdateData(
                table: "Lots",
                keyColumn: "Id",
                keyValue: new Guid("63000000-0000-4000-8000-000000000005"),
                column: "CreatedBy",
                value: null);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CancelledBy",
                table: "Reservations");

            migrationBuilder.DropColumn(
                name: "CollectedBy",
                table: "Reservations");

            migrationBuilder.DropColumn(
                name: "ReservedBy",
                table: "Reservations");

            migrationBuilder.DropColumn(
                name: "ReceivedBy",
                table: "Receipts");

            migrationBuilder.DropColumn(
                name: "CreatedBy",
                table: "Lots");
        }
    }
}
