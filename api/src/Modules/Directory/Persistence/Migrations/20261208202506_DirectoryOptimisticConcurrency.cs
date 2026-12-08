using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNexus.Modules.Directory.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DirectoryOptimisticConcurrency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "Version",
                schema: "directory",
                table: "users",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AddColumn<long>(
                name: "Version",
                schema: "directory",
                table: "tenants",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AddColumn<long>(
                name: "Version",
                schema: "directory",
                table: "roles",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AddColumn<long>(
                name: "Version",
                schema: "directory",
                table: "memberships",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AddCheckConstraint(
                name: "CK_users_version",
                schema: "directory",
                table: "users",
                sql: "\"Version\" > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_tenants_version",
                schema: "directory",
                table: "tenants",
                sql: "\"Version\" > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_roles_version",
                schema: "directory",
                table: "roles",
                sql: "\"Version\" > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_memberships_version",
                schema: "directory",
                table: "memberships",
                sql: "\"Version\" > 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_users_version",
                schema: "directory",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "CK_tenants_version",
                schema: "directory",
                table: "tenants");

            migrationBuilder.DropCheckConstraint(
                name: "CK_roles_version",
                schema: "directory",
                table: "roles");

            migrationBuilder.DropCheckConstraint(
                name: "CK_memberships_version",
                schema: "directory",
                table: "memberships");

            migrationBuilder.DropColumn(
                name: "Version",
                schema: "directory",
                table: "users");

            migrationBuilder.DropColumn(
                name: "Version",
                schema: "directory",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "Version",
                schema: "directory",
                table: "roles");

            migrationBuilder.DropColumn(
                name: "Version",
                schema: "directory",
                table: "memberships");
        }
    }
}
