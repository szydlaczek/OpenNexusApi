using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNexus.Modules.Integrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class JobCancellation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_jobs_lease",
                schema: "integrations",
                table: "jobs");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CancellationRequestedAt",
                schema: "integrations",
                table: "jobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_jobs_lease",
                schema: "integrations",
                table: "jobs",
                sql: "(\"State\" = 'Cancelled' AND \"Attempts\" >= 0 AND \"CancellationRequestedAt\" IS NOT NULL\n    AND \"Failure\" IS NULL AND \"LeaseToken\" IS NULL AND \"LeaseUntil\" IS NULL)\nOR (\"CancellationRequestedAt\" IS NULL AND (\n(\"State\" = 'Pending' AND \"LeaseToken\" IS NULL AND \"LeaseUntil\" IS NULL AND\n    ((\"Attempts\" = 0 AND \"Failure\" IS NULL) OR\n     (\"Attempts\" BETWEEN 1 AND 2 AND \"Failure\" IS NOT NULL AND \"Failure\" IN ('Transient','Timeout'))))\nOR (\"State\" = 'Running' AND \"Attempts\" > 0 AND \"Failure\" IS NULL AND \"LeaseToken\" IS NOT NULL AND \"LeaseUntil\" IS NOT NULL)\nOR (\"State\" = 'Succeeded' AND \"Attempts\" > 0 AND \"Failure\" IS NULL AND \"LeaseToken\" IS NULL AND \"LeaseUntil\" IS NULL)\nOR (\"State\" = 'Failed' AND \"Attempts\" > 0 AND \"LeaseToken\" IS NULL AND \"LeaseUntil\" IS NULL\n    AND \"Failure\" IS NOT NULL AND \"Failure\" IN ('Transient','Timeout','Permanent','LeaseExpired'))\n))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_jobs_lease",
                schema: "integrations",
                table: "jobs");

            // An older runner cannot represent cancelled jobs. Validate before removing the timestamp.
            migrationBuilder.AddCheckConstraint(
                name: "CK_jobs_lease",
                schema: "integrations",
                table: "jobs",
                sql: "(\"State\" = 'Pending' AND \"LeaseToken\" IS NULL AND \"LeaseUntil\" IS NULL AND\n    ((\"Attempts\" = 0 AND \"Failure\" IS NULL) OR\n     (\"Attempts\" BETWEEN 1 AND 2 AND \"Failure\" IS NOT NULL AND \"Failure\" IN ('Transient','Timeout'))))\nOR (\"State\" = 'Running' AND \"Attempts\" > 0 AND \"Failure\" IS NULL AND \"LeaseToken\" IS NOT NULL AND \"LeaseUntil\" IS NOT NULL)\nOR (\"State\" = 'Succeeded' AND \"Attempts\" > 0 AND \"Failure\" IS NULL AND \"LeaseToken\" IS NULL AND \"LeaseUntil\" IS NULL)\nOR (\"State\" = 'Failed' AND \"Attempts\" > 0 AND \"LeaseToken\" IS NULL AND \"LeaseUntil\" IS NULL\n    AND \"Failure\" IS NOT NULL AND \"Failure\" IN ('Transient','Timeout','Permanent','LeaseExpired'))");

            migrationBuilder.DropColumn(
                name: "CancellationRequestedAt",
                schema: "integrations",
                table: "jobs");
        }
    }
}
