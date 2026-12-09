using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNexus.Modules.Directory.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TenantApiKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "api_keys",
                schema: "directory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    SecretHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SponsorMembershipId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RevokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CredentialVersion = table.Column<long>(type: "bigint", nullable: false),
                    Permissions = table.Column<string[]>(type: "text[]", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_api_keys", x => x.Id);
                    table.UniqueConstraint("AK_api_keys_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_api_keys_digest", "\"SecretHash\" ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("CK_api_keys_tenant_nonempty", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("CK_api_keys_versions", "\"Version\" > 0 AND \"CredentialVersion\" > 0");
                    table.ForeignKey(
                        name: "FK_api_keys_memberships_TenantId_SponsorMembershipId",
                        columns: x => new { x.TenantId, x.SponsorMembershipId },
                        principalSchema: "directory",
                        principalTable: "memberships",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_api_keys_tenants_TenantId",
                        column: x => x.TenantId,
                        principalSchema: "directory",
                        principalTable: "tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_api_keys_TenantId_CreatedAt",
                schema: "directory",
                table: "api_keys",
                columns: new[] { "TenantId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_api_keys_TenantId_SponsorMembershipId",
                schema: "directory",
                table: "api_keys",
                columns: new[] { "TenantId", "SponsorMembershipId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "api_keys",
                schema: "directory");
        }
    }
}
