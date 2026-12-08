using System;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNexus.Modules.Sales.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialSales : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "sales");

            migrationBuilder.CreateTable(
                name: "document_sequences",
                schema: "sales",
                columns: table => new
                {
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    Year = table.Column<int>(type: "integer", nullable: false),
                    LastValue = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_sequences", x => new { x.TenantId, x.Kind, x.Year });
                    table.CheckConstraint("CK_sequence_kind", "\"Kind\" IN ('Q','SO')");
                    table.CheckConstraint("CK_sequence_tenant", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("CK_sequence_value", "\"LastValue\" > 0");
                });

            migrationBuilder.CreateTable(
                name: "pipelines",
                schema: "sales",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pipelines", x => x.Id);
                    table.UniqueConstraint("AK_pipelines_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_pipelines_tenant", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                });

            migrationBuilder.CreateTable(
                name: "stages",
                schema: "sales",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PipelineId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Probability = table.Column<int>(type: "integer", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stages", x => x.Id);
                    table.UniqueConstraint("AK_stages_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.UniqueConstraint("AK_stages_TenantId_PipelineId_Id", x => new { x.TenantId, x.PipelineId, x.Id });
                    table.CheckConstraint("CK_stages_probability", "\"Probability\" BETWEEN 0 AND 100");
                    table.CheckConstraint("CK_stages_tenant", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.ForeignKey(
                        name: "FK_stages_pipelines_TenantId_PipelineId",
                        columns: x => new { x.TenantId, x.PipelineId },
                        principalSchema: "sales",
                        principalTable: "pipelines",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "opportunities",
                schema: "sales",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    PipelineId = table.Column<Guid>(type: "uuid", nullable: false),
                    StageId = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: true),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    Probability = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ExpectedCloseOn = table.Column<DateOnly>(type: "date", nullable: true),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LostReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<JsonDocument>(type: "jsonb", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_opportunities", x => x.Id);
                    table.UniqueConstraint("AK_opportunities_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_opportunities_amount", "\"Amount\" BETWEEN 0 AND 1000000000000");
                    table.CheckConstraint("CK_opportunities_probability", "\"Probability\" BETWEEN 0 AND 100");
                    table.CheckConstraint("CK_opportunities_status", "\"Status\" IN ('Open','Won','Lost')");
                    table.CheckConstraint("CK_opportunities_tenant", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.ForeignKey(
                        name: "FK_opportunities_stages_TenantId_PipelineId_StageId",
                        columns: x => new { x.TenantId, x.PipelineId, x.StageId },
                        principalSchema: "sales",
                        principalTable: "stages",
                        principalColumns: new[] { "TenantId", "PipelineId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "quotes",
                schema: "sales",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    OpportunityId = table.Column<Guid>(type: "uuid", nullable: true),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    StatusReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    StatusChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NetTotal = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    TaxTotal = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    GrossTotal = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    ValidUntil = table.Column<DateOnly>(type: "date", nullable: true),
                    CustomFields = table.Column<JsonDocument>(type: "jsonb", nullable: false),
                    Lines = table.Column<JsonDocument>(type: "jsonb", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_quotes", x => x.Id);
                    table.UniqueConstraint("AK_quotes_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_quotes_lines", "jsonb_typeof(\"Lines\") = 'array' AND jsonb_array_length(\"Lines\") BETWEEN 1 AND 100");
                    table.CheckConstraint("CK_quotes_status", "\"Status\" IN ('Draft','Sent','Accepted','Rejected','Expired','Converted')");
                    table.CheckConstraint("CK_quotes_tenant", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("CK_quotes_totals", "\"NetTotal\" >= 0 AND \"TaxTotal\" >= 0 AND \"GrossTotal\" = \"NetTotal\" + \"TaxTotal\"");
                    table.ForeignKey(
                        name: "FK_quotes_opportunities_TenantId_OpportunityId",
                        columns: x => new { x.TenantId, x.OpportunityId },
                        principalSchema: "sales",
                        principalTable: "opportunities",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "orders",
                schema: "sales",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    OpportunityId = table.Column<Guid>(type: "uuid", nullable: true),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    StatusReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    StatusChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NetTotal = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    TaxTotal = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    GrossTotal = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    SourceQuoteId = table.Column<Guid>(type: "uuid", nullable: true),
                    CustomFields = table.Column<JsonDocument>(type: "jsonb", nullable: false),
                    Lines = table.Column<JsonDocument>(type: "jsonb", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_orders", x => x.Id);
                    table.UniqueConstraint("AK_orders_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_orders_lines", "jsonb_typeof(\"Lines\") = 'array' AND jsonb_array_length(\"Lines\") BETWEEN 1 AND 100");
                    table.CheckConstraint("CK_orders_status", "\"Status\" IN ('Draft','Confirmed','Completed','Cancelled')");
                    table.CheckConstraint("CK_orders_tenant", "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("CK_orders_totals", "\"NetTotal\" >= 0 AND \"TaxTotal\" >= 0 AND \"GrossTotal\" = \"NetTotal\" + \"TaxTotal\"");
                    table.ForeignKey(
                        name: "FK_orders_opportunities_TenantId_OpportunityId",
                        columns: x => new { x.TenantId, x.OpportunityId },
                        principalSchema: "sales",
                        principalTable: "opportunities",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_orders_quotes_TenantId_SourceQuoteId",
                        columns: x => new { x.TenantId, x.SourceQuoteId },
                        principalSchema: "sales",
                        principalTable: "quotes",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_opportunities_CustomFields_gin",
                schema: "sales",
                table: "opportunities",
                column: "CustomFields")
                .Annotation("Npgsql:IndexMethod", "gin");

            migrationBuilder.CreateIndex(
                name: "IX_opportunities_TenantId_CustomerId",
                schema: "sales",
                table: "opportunities",
                columns: new[] { "TenantId", "CustomerId" });

            migrationBuilder.CreateIndex(
                name: "IX_opportunities_TenantId_PipelineId_StageId_Status",
                schema: "sales",
                table: "opportunities",
                columns: new[] { "TenantId", "PipelineId", "StageId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_orders_CustomFields_gin",
                schema: "sales",
                table: "orders",
                column: "CustomFields")
                .Annotation("Npgsql:IndexMethod", "gin");

            migrationBuilder.CreateIndex(
                name: "IX_orders_TenantId_CustomerId",
                schema: "sales",
                table: "orders",
                columns: new[] { "TenantId", "CustomerId" });

            migrationBuilder.CreateIndex(
                name: "IX_orders_TenantId_Number",
                schema: "sales",
                table: "orders",
                columns: new[] { "TenantId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_orders_TenantId_OpportunityId",
                schema: "sales",
                table: "orders",
                columns: new[] { "TenantId", "OpportunityId" });

            migrationBuilder.CreateIndex(
                name: "IX_orders_TenantId_SourceQuoteId",
                schema: "sales",
                table: "orders",
                columns: new[] { "TenantId", "SourceQuoteId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_pipelines_TenantId_NormalizedName",
                schema: "sales",
                table: "pipelines",
                columns: new[] { "TenantId", "NormalizedName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_quotes_CustomFields_gin",
                schema: "sales",
                table: "quotes",
                column: "CustomFields")
                .Annotation("Npgsql:IndexMethod", "gin");

            migrationBuilder.CreateIndex(
                name: "IX_quotes_TenantId_CustomerId",
                schema: "sales",
                table: "quotes",
                columns: new[] { "TenantId", "CustomerId" });

            migrationBuilder.CreateIndex(
                name: "IX_quotes_TenantId_Number",
                schema: "sales",
                table: "quotes",
                columns: new[] { "TenantId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_quotes_TenantId_OpportunityId",
                schema: "sales",
                table: "quotes",
                columns: new[] { "TenantId", "OpportunityId" });
                    // Cross-context FK: keep foreign module entities out of the Sales model.
            migrationBuilder.AddForeignKey(
                name: "FK_sales_opportunities_customers",
                schema: "sales", table: "opportunities",
                columns: new[] { "TenantId", "CustomerId" },
                principalSchema: "customers", principalTable: "customers",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);
            // Cross-context FK: keep foreign module entities out of the Sales model.
            migrationBuilder.AddForeignKey(
                name: "FK_sales_quotes_customers",
                schema: "sales", table: "quotes",
                columns: new[] { "TenantId", "CustomerId" },
                principalSchema: "customers", principalTable: "customers",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);
            // Cross-context FK: keep foreign module entities out of the Sales model.
            migrationBuilder.AddForeignKey(
                name: "FK_sales_orders_customers",
                schema: "sales", table: "orders",
                columns: new[] { "TenantId", "CustomerId" },
                principalSchema: "customers", principalTable: "customers",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "document_sequences",
                schema: "sales");

            migrationBuilder.DropTable(
                name: "orders",
                schema: "sales");

            migrationBuilder.DropTable(
                name: "quotes",
                schema: "sales");

            migrationBuilder.DropTable(
                name: "opportunities",
                schema: "sales");

            migrationBuilder.DropTable(
                name: "stages",
                schema: "sales");

            migrationBuilder.DropTable(
                name: "pipelines",
                schema: "sales");
        }
    }
}
