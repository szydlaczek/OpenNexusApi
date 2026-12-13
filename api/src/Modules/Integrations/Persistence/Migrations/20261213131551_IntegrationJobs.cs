using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNexus.Modules.Integrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class IntegrationJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "jobs",
                schema: "integrations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    KindVersion = table.Column<int>(type: "integer", nullable: false),
                    Reference = table.Column<Guid>(type: "uuid", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    AvailableAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LeaseToken = table.Column<Guid>(type: "uuid", nullable: true),
                    LeaseUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_jobs", x => x.Id);
                    table.ForeignKey("FK_jobs_tenant", x => x.TenantId, "tenants", "Id",
                        principalSchema: "directory", onDelete: ReferentialAction.Restrict);
                    table.UniqueConstraint("AK_jobs_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_jobs_lease", "(\"State\" = 'Pending' AND \"Attempts\" = 0 AND \"LeaseToken\" IS NULL AND \"LeaseUntil\" IS NULL)\nOR (\"State\" = 'Running' AND \"Attempts\" > 0 AND \"LeaseToken\" IS NOT NULL AND \"LeaseUntil\" IS NOT NULL)");
                    table.CheckConstraint("CK_jobs_tenant", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                });

            migrationBuilder.CreateIndex(
                name: "IX_jobs_TenantId_Kind_IdempotencyKey",
                schema: "integrations",
                table: "jobs",
                columns: new[] { "TenantId", "Kind", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_jobs_TenantId_State_AvailableAt_Id",
                schema: "integrations",
                table: "jobs",
                columns: new[] { "TenantId", "State", "AvailableAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_jobs_TenantId_State_LeaseUntil_Id",
                schema: "integrations",
                table: "jobs",
                columns: new[] { "TenantId", "State", "LeaseUntil", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "jobs",
                schema: "integrations");
        }
    }
}
