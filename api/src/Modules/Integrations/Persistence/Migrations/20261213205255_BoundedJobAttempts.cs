using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNexus.Modules.Integrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BoundedJobAttempts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_jobs_lease",
                schema: "integrations",
                table: "jobs");

            migrationBuilder.AddColumn<string>(
                name: "Failure",
                schema: "integrations",
                table: "jobs",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_jobs_lease",
                schema: "integrations",
                table: "jobs",
                sql: "(\"State\" = 'Pending' AND \"LeaseToken\" IS NULL AND \"LeaseUntil\" IS NULL AND\n    ((\"Attempts\" = 0 AND \"Failure\" IS NULL) OR\n     (\"Attempts\" BETWEEN 1 AND 2 AND \"Failure\" IS NOT NULL AND \"Failure\" IN ('Transient','Timeout'))))\nOR (\"State\" = 'Running' AND \"Attempts\" > 0 AND \"Failure\" IS NULL AND \"LeaseToken\" IS NOT NULL AND \"LeaseUntil\" IS NOT NULL)\nOR (\"State\" = 'Succeeded' AND \"Attempts\" > 0 AND \"Failure\" IS NULL AND \"LeaseToken\" IS NULL AND \"LeaseUntil\" IS NULL)\nOR (\"State\" = 'Failed' AND \"Attempts\" > 0 AND \"LeaseToken\" IS NULL AND \"LeaseUntil\" IS NULL\n    AND \"Failure\" IS NOT NULL AND \"Failure\" IN ('Transient','Timeout','Permanent','LeaseExpired'))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_jobs_lease",
                schema: "integrations",
                table: "jobs");

            // Reject retries and terminal failures before removing the only stored failure code.
            migrationBuilder.AddCheckConstraint(
                name: "CK_jobs_lease",
                schema: "integrations",
                table: "jobs",
                sql: "(\"State\" = 'Pending' AND \"Attempts\" = 0 AND \"LeaseToken\" IS NULL AND \"LeaseUntil\" IS NULL)\nOR (\"State\" = 'Running' AND \"Attempts\" > 0 AND \"LeaseToken\" IS NOT NULL AND \"LeaseUntil\" IS NOT NULL)\nOR (\"State\" = 'Succeeded' AND \"Attempts\" > 0 AND \"LeaseToken\" IS NULL AND \"LeaseUntil\" IS NULL)");

            migrationBuilder.DropColumn(
                name: "Failure",
                schema: "integrations",
                table: "jobs");
        }
    }
}
