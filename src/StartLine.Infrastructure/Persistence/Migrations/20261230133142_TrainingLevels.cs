using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StartLine.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TrainingLevels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Level",
                table: "SavedPlans",
                type: "nvarchar(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "LevelFrom",
                table: "SavedPlans",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "LevelFromKm",
                table: "SavedPlans",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "LevelFromLongKm",
                table: "SavedPlans",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Workouts",
                table: "SavedPlans",
                type: "nvarchar(8)",
                maxLength: 8,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Level",
                table: "SavedPlans");

            migrationBuilder.DropColumn(
                name: "LevelFrom",
                table: "SavedPlans");

            migrationBuilder.DropColumn(
                name: "LevelFromKm",
                table: "SavedPlans");

            migrationBuilder.DropColumn(
                name: "LevelFromLongKm",
                table: "SavedPlans");

            migrationBuilder.DropColumn(
                name: "Workouts",
                table: "SavedPlans");
        }
    }
}
