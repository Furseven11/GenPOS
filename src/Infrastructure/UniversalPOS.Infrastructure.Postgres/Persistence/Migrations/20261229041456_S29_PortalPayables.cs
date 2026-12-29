using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class S29_PortalPayables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "document_id",
                schema: "reporting",
                table: "supplier_ledger",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "note",
                schema: "reporting",
                table: "supplier_ledger",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "posted_by",
                schema: "reporting",
                table: "supplier_ledger",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "reversal_of_id",
                schema: "reporting",
                table: "supplier_ledger",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_supplier_ledger_document_id",
                schema: "reporting",
                table: "supplier_ledger",
                column: "document_id",
                filter: "document_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_supplier_ledger_reversal_of_id",
                schema: "reporting",
                table: "supplier_ledger",
                column: "reversal_of_id",
                unique: true,
                filter: "reversal_of_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_supplier_ledger_document_id",
                schema: "reporting",
                table: "supplier_ledger");

            migrationBuilder.DropIndex(
                name: "ix_supplier_ledger_reversal_of_id",
                schema: "reporting",
                table: "supplier_ledger");

            migrationBuilder.DropColumn(
                name: "document_id",
                schema: "reporting",
                table: "supplier_ledger");

            migrationBuilder.DropColumn(
                name: "note",
                schema: "reporting",
                table: "supplier_ledger");

            migrationBuilder.DropColumn(
                name: "posted_by",
                schema: "reporting",
                table: "supplier_ledger");

            migrationBuilder.DropColumn(
                name: "reversal_of_id",
                schema: "reporting",
                table: "supplier_ledger");
        }
    }
}
