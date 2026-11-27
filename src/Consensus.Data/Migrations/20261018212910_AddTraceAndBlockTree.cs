using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Consensus.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddTraceAndBlockTree : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Blocks_Hash",
                table: "Blocks");

            migrationBuilder.DropIndex(
                name: "IX_Blocks_SimulationRunId_BlockNumber",
                table: "Blocks");

            migrationBuilder.AddColumn<string>(
                name: "EngineVersion",
                table: "SimulationRuns",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TraceHeader",
                table: "SimulationRuns",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Trace",
                table: "ConsensusRounds",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "FinalizedAtMs",
                table: "Blocks",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsCanonical",
                table: "Blocks",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.CreateIndex(
                name: "IX_Blocks_Hash",
                table: "Blocks",
                column: "Hash");

            migrationBuilder.CreateIndex(
                name: "IX_Blocks_SimulationRunId_BlockNumber",
                table: "Blocks",
                columns: new[] { "SimulationRunId", "BlockNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_Blocks_SimulationRunId_Hash",
                table: "Blocks",
                columns: new[] { "SimulationRunId", "Hash" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Blocks_Hash",
                table: "Blocks");

            migrationBuilder.DropIndex(
                name: "IX_Blocks_SimulationRunId_BlockNumber",
                table: "Blocks");

            migrationBuilder.DropIndex(
                name: "IX_Blocks_SimulationRunId_Hash",
                table: "Blocks");

            migrationBuilder.DropColumn(
                name: "EngineVersion",
                table: "SimulationRuns");

            migrationBuilder.DropColumn(
                name: "TraceHeader",
                table: "SimulationRuns");

            migrationBuilder.DropColumn(
                name: "Trace",
                table: "ConsensusRounds");

            migrationBuilder.DropColumn(
                name: "FinalizedAtMs",
                table: "Blocks");

            migrationBuilder.DropColumn(
                name: "IsCanonical",
                table: "Blocks");

            migrationBuilder.CreateIndex(
                name: "IX_Blocks_Hash",
                table: "Blocks",
                column: "Hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Blocks_SimulationRunId_BlockNumber",
                table: "Blocks",
                columns: new[] { "SimulationRunId", "BlockNumber" },
                unique: true);
        }
    }
}
