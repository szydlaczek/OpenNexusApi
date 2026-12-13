using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenNexus.Modules.Integrations.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class UserProbeActor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ActorIssuer",
                schema: "integrations",
                table: "jobs",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ActorSubject",
                schema: "integrations",
                table: "jobs",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_jobs_actor",
                schema: "integrations",
                table: "jobs",
                sql: "(\"Kind\" = 'probe' AND \"ActorIssuer\" IS NULL AND \"ActorSubject\" IS NULL)\nOR (\"Kind\" = 'user-probe' AND \"ActorIssuer\" IS NOT NULL AND btrim(\"ActorIssuer\") <> ''\n    AND \"ActorSubject\" IS NOT NULL AND btrim(\"ActorSubject\") <> '')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Validate under the DDL lock before discarding any attribution.
            migrationBuilder.AddCheckConstraint("CK_jobs_technical_only", "jobs", "\"Kind\" = 'probe'", schema: "integrations");
            migrationBuilder.DropCheckConstraint("CK_jobs_technical_only", "jobs", schema: "integrations");

            migrationBuilder.DropCheckConstraint(
                name: "CK_jobs_actor",
                schema: "integrations",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "ActorIssuer",
                schema: "integrations",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "ActorSubject",
                schema: "integrations",
                table: "jobs");
        }
    }
}
