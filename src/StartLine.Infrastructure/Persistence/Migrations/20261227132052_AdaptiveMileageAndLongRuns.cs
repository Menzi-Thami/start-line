using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StartLine.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AdaptiveMileageAndLongRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "DeclinedGoalSeconds",
                table: "SavedPlans",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ReplanGoalSeconds",
                table: "SavedPlans",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Durability",
                table: "CoachWeeks",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "GoalSeconds",
                table: "CoachWeeks",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LongRun",
                table: "CoachWeeks",
                type: "nvarchar(24)",
                maxLength: 24,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "WeeklyKm",
                table: "CoachWeeks",
                type: "float",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DeclinedGoalSeconds",
                table: "SavedPlans");

            migrationBuilder.DropColumn(
                name: "ReplanGoalSeconds",
                table: "SavedPlans");

            migrationBuilder.DropColumn(
                name: "Durability",
                table: "CoachWeeks");

            migrationBuilder.DropColumn(
                name: "GoalSeconds",
                table: "CoachWeeks");

            migrationBuilder.DropColumn(
                name: "LongRun",
                table: "CoachWeeks");

            migrationBuilder.DropColumn(
                name: "WeeklyKm",
                table: "CoachWeeks");
        }
    }
}
