using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Trader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFootballForecasts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ForecastMatches",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EventId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Competition = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Home = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Away = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Start = table.Column<long>(type: "INTEGER", nullable: false),
                    HomeOdds = table.Column<double>(type: "REAL", nullable: false),
                    DrawOdds = table.Column<double>(type: "REAL", nullable: false),
                    AwayOdds = table.Column<double>(type: "REAL", nullable: false),
                    OddsAt = table.Column<long>(type: "INTEGER", nullable: false),
                    HomeGoals = table.Column<int>(type: "INTEGER", nullable: true),
                    AwayGoals = table.Column<int>(type: "INTEGER", nullable: true),
                    Voided = table.Column<bool>(type: "INTEGER", nullable: false),
                    ManualResult = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ForecastMatches", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MatchForecasts",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    MatchId = table.Column<long>(type: "INTEGER", nullable: false),
                    Forecaster = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    UserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Home = table.Column<double>(type: "REAL", nullable: false),
                    Draw = table.Column<double>(type: "REAL", nullable: false),
                    Away = table.Column<double>(type: "REAL", nullable: false),
                    HomeOdds = table.Column<double>(type: "REAL", nullable: false),
                    DrawOdds = table.Column<double>(type: "REAL", nullable: false),
                    AwayOdds = table.Column<double>(type: "REAL", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    Evidence = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MatchForecasts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MatchForecasts_ForecastMatches_MatchId",
                        column: x => x.MatchId,
                        principalTable: "ForecastMatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ValueSignals",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    MatchId = table.Column<long>(type: "INTEGER", nullable: false),
                    Outcome = table.Column<int>(type: "INTEGER", nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Price = table.Column<double>(type: "REAL", nullable: false),
                    FairProbability = table.Column<double>(type: "REAL", nullable: false),
                    Reference = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Books = table.Column<int>(type: "INTEGER", nullable: false),
                    FirstSeenAt = table.Column<long>(type: "INTEGER", nullable: false),
                    LastSeenAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ValueSignals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ValueSignals_ForecastMatches_MatchId",
                        column: x => x.MatchId,
                        principalTable: "ForecastMatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ForecastMatches_EventId",
                table: "ForecastMatches",
                column: "EventId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ForecastMatches_Start",
                table: "ForecastMatches",
                column: "Start");

            migrationBuilder.CreateIndex(
                name: "IX_MatchForecasts_MatchId_Forecaster_UserId",
                table: "MatchForecasts",
                columns: new[] { "MatchId", "Forecaster", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ValueSignals_MatchId_Outcome",
                table: "ValueSignals",
                columns: new[] { "MatchId", "Outcome" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MatchForecasts");

            migrationBuilder.DropTable(
                name: "ValueSignals");

            migrationBuilder.DropTable(
                name: "ForecastMatches");
        }
    }
}
