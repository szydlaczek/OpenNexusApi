using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNexus.Modules.Sales.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OpportunityContacts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ContactId",
                schema: "sales",
                table: "opportunities",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_opportunities_TenantId_ContactId_CustomerId",
                schema: "sales",
                table: "opportunities",
                columns: new[] { "TenantId", "ContactId", "CustomerId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_opportunities_contact",
                schema: "sales",
                table: "opportunities",
                sql: "\"ContactId\" IS NULL OR (\"ContactId\" <> '00000000-0000-0000-0000-000000000000'::uuid AND \"CustomerId\" IS NOT NULL)");

            // Cross-context FK: Contacts owns the unique principal index, not an EF entity in this model.
            migrationBuilder.AddForeignKey(
                name: "FK_opportunities_contacts_customer",
                schema: "sales",
                table: "opportunities",
                columns: new[] { "TenantId", "ContactId", "CustomerId" },
                principalSchema: "contacts",
                principalTable: "contacts",
                principalColumns: new[] { "TenantId", "Id", "CustomerId" },
                onUpdate: ReferentialAction.Restrict,
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_opportunities_contacts_customer",
                schema: "sales",
                table: "opportunities");

            migrationBuilder.DropIndex(
                name: "IX_opportunities_TenantId_ContactId_CustomerId",
                schema: "sales",
                table: "opportunities");

            migrationBuilder.DropCheckConstraint(
                name: "CK_opportunities_contact",
                schema: "sales",
                table: "opportunities");

            migrationBuilder.DropColumn(
                name: "ContactId",
                schema: "sales",
                table: "opportunities");
        }
    }
}
