using System;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNexus.Modules.Activities.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialActivities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "activities");

            migrationBuilder.CreateTable(
                name: "activities",
                schema: "activities",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: true),
                    ContactId = table.Column<Guid>(type: "uuid", nullable: true),
                    DueAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    StartsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    EndsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<JsonDocument>(type: "jsonb", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_activities", x => x.Id);
                    table.UniqueConstraint("AK_activities_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_activities_single_target", "\"CustomerId\" IS NULL OR \"ContactId\" IS NULL");
                    table.CheckConstraint("CK_activities_tenant_nonempty", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("CK_activities_time_range", "\"EndsAt\" IS NULL OR (\"StartsAt\" IS NOT NULL AND \"EndsAt\" >= \"StartsAt\")");
                });

            migrationBuilder.CreateIndex(
                name: "IX_activities_CustomFields_gin",
                schema: "activities",
                table: "activities",
                column: "CustomFields")
                .Annotation("Npgsql:IndexMethod", "gin");

            migrationBuilder.CreateIndex(
                name: "IX_activities_TenantId_ContactId",
                schema: "activities",
                table: "activities",
                columns: new[] { "TenantId", "ContactId" });

            migrationBuilder.CreateIndex(
                name: "IX_activities_TenantId_CustomerId",
                schema: "activities",
                table: "activities",
                columns: new[] { "TenantId", "CustomerId" });

            migrationBuilder.CreateIndex(
                name: "IX_activities_TenantId_Status_DueAt",
                schema: "activities",
                table: "activities",
                columns: new[] { "TenantId", "Status", "DueAt" });
            // Physical cross-context references: no foreign module entities are imported into this EF model.
            migrationBuilder.AddForeignKey(
                name: "FK_activities_customers_CustomerId",
                schema: "activities", table: "activities", columns: new[] { "TenantId", "CustomerId" },
                principalSchema: "customers", principalTable: "customers", principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(
                name: "FK_activities_contacts_ContactId",
                schema: "activities", table: "activities", columns: new[] { "TenantId", "ContactId" },
                principalSchema: "contacts", principalTable: "contacts", principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "activities",
                schema: "activities");
        }
    }
}
