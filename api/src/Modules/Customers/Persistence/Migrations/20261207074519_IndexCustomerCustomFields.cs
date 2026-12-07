using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNexus.Modules.Customers.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class IndexCustomerCustomFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_customers_CustomFields_gin",
                schema: "customers",
                table: "customers",
                column: "CustomFields")
                .Annotation("Npgsql:IndexMethod", "gin");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_customers_CustomFields_gin",
                schema: "customers",
                table: "customers");
        }
    }
}
