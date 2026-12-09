using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNexus.Modules.Contacts.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ContactCustomerReferenceKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_contacts_TenantId_Id_CustomerId",
                schema: "contacts",
                table: "contacts",
                columns: new[] { "TenantId", "Id", "CustomerId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_contacts_TenantId_Id_CustomerId",
                schema: "contacts",
                table: "contacts");
        }
    }
}
