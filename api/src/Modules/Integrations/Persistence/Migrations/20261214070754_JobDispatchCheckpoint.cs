using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNexus.Modules.Integrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class JobDispatchCheckpoint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "job_checkpoint",
                schema: "integrations",
                columns: table => new
                {
                    Singleton = table.Column<bool>(type: "boolean", nullable: false),
                    AfterTenant = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_job_checkpoint", x => x.Singleton);
                    table.CheckConstraint("CK_job_checkpoint_singleton", "\"Singleton\"");
                });

            migrationBuilder.InsertData(
                schema: "integrations",
                table: "job_checkpoint",
                columns: new[] { "Singleton", "AfterTenant", "Revision" },
                values: new object[] { true, new Guid("00000000-0000-0000-0000-000000000000"), 0L });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Refuse to discard progress in the middle of a pass.
            migrationBuilder.AddCheckConstraint(
                name: "CK_job_checkpoint_at_start",
                schema: "integrations",
                table: "job_checkpoint",
                sql: "\"AfterTenant\" = '00000000-0000-0000-0000-000000000000'::uuid");

            migrationBuilder.DropTable(
                name: "job_checkpoint",
                schema: "integrations");
        }
    }
}
