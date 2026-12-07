using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StartLine.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PrivateCoachPilot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PilotBenchmarks",
                table: "SavedPlans",
                type: "nvarchar(max)",
                nullable: false,
                defaultValueSql: "N'[]'");

            migrationBuilder.AddColumn<string>(
                name: "PilotConsent",
                table: "SavedPlans",
                type: "nvarchar(max)",
                nullable: false,
                defaultValueSql: "N'{\"AssistantAccess\":false,\"AutoEase\":false}'");

            migrationBuilder.AddColumn<string>(
                name: "PilotRevisions",
                table: "SavedPlans",
                type: "nvarchar(max)",
                nullable: false,
                defaultValueSql: "N'[]'");

            migrationBuilder.AddColumn<string>(
                name: "PilotWrittenPrescription",
                table: "SavedPlans",
                type: "nvarchar(max)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PilotBenchmarks",
                table: "SavedPlans");

            migrationBuilder.DropColumn(
                name: "PilotConsent",
                table: "SavedPlans");

            migrationBuilder.DropColumn(
                name: "PilotRevisions",
                table: "SavedPlans");

            migrationBuilder.DropColumn(
                name: "PilotWrittenPrescription",
                table: "SavedPlans");
        }
    }
}
