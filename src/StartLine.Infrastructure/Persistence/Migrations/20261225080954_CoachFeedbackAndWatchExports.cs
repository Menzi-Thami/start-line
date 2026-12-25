using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StartLine.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CoachFeedbackAndWatchExports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Cramps",
                table: "SessionCheckIns",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "Ill",
                table: "SessionCheckIns",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Soreness",
                table: "SessionCheckIns",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValueSql: "N'None'");

            migrationBuilder.CreateTable(
                name: "WatchExports",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SavedPlanId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExportedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Fingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WatchExports", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WatchExports_SavedPlans_SavedPlanId",
                        column: x => x.SavedPlanId,
                        principalTable: "SavedPlans",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WatchExports_SavedPlanId_SessionId",
                table: "WatchExports",
                columns: new[] { "SavedPlanId", "SessionId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WatchExports");

            migrationBuilder.DropColumn(
                name: "Cramps",
                table: "SessionCheckIns");

            migrationBuilder.DropColumn(
                name: "Ill",
                table: "SessionCheckIns");

            migrationBuilder.DropColumn(
                name: "Soreness",
                table: "SessionCheckIns");
        }
    }
}
