using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Trader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMatchStatistics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "StatMatches",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false),
                    LeagueId = table.Column<int>(type: "INTEGER", nullable: false),
                    Season = table.Column<int>(type: "INTEGER", nullable: false),
                    Start = table.Column<long>(type: "INTEGER", nullable: false),
                    HomeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Home = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    AwayId = table.Column<int>(type: "INTEGER", nullable: false),
                    Away = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    RefereeId = table.Column<int>(type: "INTEGER", nullable: true),
                    Referee = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    RegularStage = table.Column<bool>(type: "INTEGER", nullable: false),
                    HomeGoals = table.Column<int>(type: "INTEGER", nullable: true),
                    AwayGoals = table.Column<int>(type: "INTEGER", nullable: true),
                    HomeShots = table.Column<int>(type: "INTEGER", nullable: true),
                    AwayShots = table.Column<int>(type: "INTEGER", nullable: true),
                    HomeOnTarget = table.Column<int>(type: "INTEGER", nullable: true),
                    AwayOnTarget = table.Column<int>(type: "INTEGER", nullable: true),
                    HomeCorners = table.Column<int>(type: "INTEGER", nullable: true),
                    AwayCorners = table.Column<int>(type: "INTEGER", nullable: true),
                    HomeOffsides = table.Column<int>(type: "INTEGER", nullable: true),
                    AwayOffsides = table.Column<int>(type: "INTEGER", nullable: true),
                    HomeFouls = table.Column<int>(type: "INTEGER", nullable: true),
                    AwayFouls = table.Column<int>(type: "INTEGER", nullable: true),
                    HomeCards = table.Column<int>(type: "INTEGER", nullable: true),
                    AwayCards = table.Column<int>(type: "INTEGER", nullable: true),
                    HasStats = table.Column<bool>(type: "INTEGER", nullable: false),
                    StatsTries = table.Column<int>(type: "INTEGER", nullable: false),
                    StatsTriedAt = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StatMatches", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StatBets",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    UserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    MatchId = table.Column<long>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Side = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Line = table.Column<double>(type: "REAL", nullable: false),
                    Over = table.Column<bool>(type: "INTEGER", nullable: false),
                    Price = table.Column<double>(type: "REAL", nullable: false),
                    Probability = table.Column<double>(type: "REAL", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StatBets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StatBets_StatMatches_MatchId",
                        column: x => x.MatchId,
                        principalTable: "StatMatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "StatForecasts",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    MatchId = table.Column<long>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Model = table.Column<string>(type: "TEXT", nullable: false),
                    Average = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StatForecasts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StatForecasts_StatMatches_MatchId",
                        column: x => x.MatchId,
                        principalTable: "StatMatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StatBets_MatchId",
                table: "StatBets",
                column: "MatchId");

            migrationBuilder.CreateIndex(
                name: "IX_StatBets_UserId_MatchId",
                table: "StatBets",
                columns: new[] { "UserId", "MatchId" });

            migrationBuilder.CreateIndex(
                name: "IX_StatForecasts_MatchId_Kind",
                table: "StatForecasts",
                columns: new[] { "MatchId", "Kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StatMatches_LeagueId_Season",
                table: "StatMatches",
                columns: new[] { "LeagueId", "Season" });

            migrationBuilder.CreateIndex(
                name: "IX_StatMatches_Start",
                table: "StatMatches",
                column: "Start");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StatBets");

            migrationBuilder.DropTable(
                name: "StatForecasts");

            migrationBuilder.DropTable(
                name: "StatMatches");
        }
    }
}
