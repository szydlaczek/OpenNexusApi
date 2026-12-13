using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNexus.Modules.Integrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class JobCompletion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_jobs_lease",
                schema: "integrations",
                table: "jobs");

            migrationBuilder.CreateTable(
                name: "job_receipts",
                schema: "integrations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JobId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_job_receipts", x => x.Id);
                    table.UniqueConstraint("AK_job_receipts_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_job_receipts_tenant", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.ForeignKey(
                        name: "FK_job_receipts_jobs_TenantId_JobId",
                        columns: x => new { x.TenantId, x.JobId },
                        principalSchema: "integrations",
                        principalTable: "jobs",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_jobs_lease",
                schema: "integrations",
                table: "jobs",
                sql: "(\"State\" = 'Pending' AND \"Attempts\" = 0 AND \"LeaseToken\" IS NULL AND \"LeaseUntil\" IS NULL)\nOR (\"State\" = 'Running' AND \"Attempts\" > 0 AND \"LeaseToken\" IS NOT NULL AND \"LeaseUntil\" IS NOT NULL)\nOR (\"State\" = 'Succeeded' AND \"Attempts\" > 0 AND \"LeaseToken\" IS NULL AND \"LeaseUntil\" IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_job_receipts_TenantId_JobId",
                schema: "integrations",
                table: "job_receipts",
                columns: new[] { "TenantId", "JobId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Validate the old state set before dropping any receipt. Never requeue a committed effect.
            migrationBuilder.DropCheckConstraint(
                name: "CK_jobs_lease",
                schema: "integrations",
                table: "jobs");

            migrationBuilder.AddCheckConstraint(
                name: "CK_jobs_lease",
                schema: "integrations",
                table: "jobs",
                sql: "(\"State\" = 'Pending' AND \"Attempts\" = 0 AND \"LeaseToken\" IS NULL AND \"LeaseUntil\" IS NULL)\nOR (\"State\" = 'Running' AND \"Attempts\" > 0 AND \"LeaseToken\" IS NOT NULL AND \"LeaseUntil\" IS NOT NULL)");

            migrationBuilder.DropTable(
                name: "job_receipts",
                schema: "integrations");
        }
    }
}
