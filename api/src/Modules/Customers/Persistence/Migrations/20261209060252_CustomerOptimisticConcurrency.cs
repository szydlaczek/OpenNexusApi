using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNexus.Modules.Customers.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CustomerOptimisticConcurrency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "Version",
                schema: "customers",
                table: "customers",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AddCheckConstraint(
                name: "CK_customers_version",
                schema: "customers",
                table: "customers",
                sql: "\"Version\" > 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_customers_version",
                schema: "customers",
                table: "customers");

            migrationBuilder.DropColumn(
                name: "Version",
                schema: "customers",
                table: "customers");
        }
    }
}
