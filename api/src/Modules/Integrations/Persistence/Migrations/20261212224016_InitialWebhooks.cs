using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNexus.Modules.Integrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialWebhooks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "integrations");

            migrationBuilder.CreateTable(
                name: "receipts",
                schema: "integrations",
                columns: table => new
                {
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipts", x => x.EventId);
                });

            migrationBuilder.CreateTable(
                name: "subscriptions",
                schema: "integrations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Url = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    SponsorIssuer = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    SponsorSubject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    ProtectedSecret = table.Column<string>(type: "character varying(8192)", maxLength: 8192, nullable: false),
                    StartsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    SecretVersion = table.Column<long>(type: "bigint", nullable: false),
                    EntityTypes = table.Column<string[]>(type: "text[]", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_subscriptions", x => x.Id);
                    table.UniqueConstraint("AK_subscriptions_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_subscriptions_tenant", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("CK_subscriptions_versions", "\"Version\" > 0 AND \"SecretVersion\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "deliveries",
                schema: "integrations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SubscriptionId = table.Column<Guid>(type: "uuid", nullable: false),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    EntityType = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    Payload = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false),
                    State = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    CycleAttempts = table.Column<int>(type: "integer", nullable: false),
                    AvailableAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastError = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_deliveries", x => x.Id);
                    table.UniqueConstraint("AK_deliveries_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_deliveries_counts", "\"Version\" > 0 AND \"Attempts\" >= 0 AND \"CycleAttempts\" BETWEEN 0 AND 5 AND \"Attempts\" >= \"CycleAttempts\"");
                    table.CheckConstraint("CK_deliveries_state", "\"State\" IN ('Pending','Succeeded','Failed','Suspended')");
                    table.CheckConstraint("CK_deliveries_tenant", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.ForeignKey(
                        name: "FK_deliveries_subscriptions_TenantId_SubscriptionId",
                        columns: x => new { x.TenantId, x.SubscriptionId },
                        principalSchema: "integrations",
                        principalTable: "subscriptions",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "attempts",
                schema: "integrations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DeliveryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    AttemptedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    HttpStatus = table.Column<int>(type: "integer", nullable: true),
                    Error = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_attempts", x => x.Id);
                    table.UniqueConstraint("AK_attempts_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_attempts_number", "\"Number\" > 0");
                    table.CheckConstraint("CK_attempts_tenant", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.ForeignKey(
                        name: "FK_attempts_deliveries_TenantId_DeliveryId",
                        columns: x => new { x.TenantId, x.DeliveryId },
                        principalSchema: "integrations",
                        principalTable: "deliveries",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            // Physical cross-context references: no foreign module entities enter this EF model.
            // This dependent feature owns the supporting unique index; rollback removes it last.
            migrationBuilder.Sql("CREATE UNIQUE INDEX \"IX_entries_WebhookSource\" ON audit.entries (\"TenantId\",\"Id\");");
            foreach (var table in new[] { "subscriptions", "deliveries", "attempts", "receipts" })
                migrationBuilder.AddForeignKey("FK_" + table + "_tenant", table, "TenantId", "tenants",
                    schema: "integrations", principalSchema: "directory", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            foreach (var table in new[] { "deliveries", "receipts" })
            {
                migrationBuilder.AddForeignKey("FK_" + table + "_source", table, "EventId", "outbox",
                    schema: "integrations", principalSchema: "messaging", principalColumn: "EventId", onDelete: ReferentialAction.Restrict);
                migrationBuilder.AddForeignKey("FK_" + table + "_source_tenant", table,
                    columns: new[] { "TenantId", "EventId" }, principalTable: "entries", principalColumns: new[] { "TenantId", "Id" },
                    schema: "integrations", principalSchema: "audit", onDelete: ReferentialAction.Restrict);
            }

            migrationBuilder.CreateIndex(
                name: "IX_attempts_TenantId_DeliveryId_Number",
                schema: "integrations",
                table: "attempts",
                columns: new[] { "TenantId", "DeliveryId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_deliveries_State_AvailableAt_Id",
                schema: "integrations",
                table: "deliveries",
                columns: new[] { "State", "AvailableAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_deliveries_TenantId_SubscriptionId_EventId",
                schema: "integrations",
                table: "deliveries",
                columns: new[] { "TenantId", "SubscriptionId", "EventId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_subscriptions_TenantId_CreatedAt_Id",
                schema: "integrations",
                table: "subscriptions",
                columns: new[] { "TenantId", "CreatedAt", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "attempts",
                schema: "integrations");

            migrationBuilder.DropTable(
                name: "receipts",
                schema: "integrations");

            migrationBuilder.DropTable(
                name: "deliveries",
                schema: "integrations");

            migrationBuilder.DropTable(
                name: "subscriptions",
                schema: "integrations");
            migrationBuilder.Sql("DROP INDEX audit.\"IX_entries_WebhookSource\";");
        }
    }
}
