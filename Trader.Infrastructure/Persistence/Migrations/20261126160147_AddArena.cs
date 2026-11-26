using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Trader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddArena : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ArenaEquity",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    BotKey = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Day = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Equity = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArenaEquity", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ArenaTrades",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    BotKey = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Symbol = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    AssetClass = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Direction = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                    SignalBarTime = table.Column<long>(type: "INTEGER", nullable: false),
                    DecidedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    StopDistance = table.Column<double>(type: "REAL", nullable: false),
                    TargetDistance = table.Column<double>(type: "REAL", nullable: true),
                    MaxBars = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    OpenedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    EntryPrice = table.Column<double>(type: "REAL", nullable: true),
                    Quantity = table.Column<double>(type: "REAL", nullable: false),
                    RiskAmount = table.Column<double>(type: "REAL", nullable: false),
                    StopLoss = table.Column<double>(type: "REAL", nullable: true),
                    TakeProfit = table.Column<double>(type: "REAL", nullable: true),
                    BarsHeld = table.Column<int>(type: "INTEGER", nullable: false),
                    LastPrice = table.Column<double>(type: "REAL", nullable: true),
                    ClosedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    ExitPrice = table.Column<double>(type: "REAL", nullable: true),
                    ExitReason = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    NetPnl = table.Column<double>(type: "REAL", nullable: true),
                    NetR = table.Column<double>(type: "REAL", nullable: true),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArenaTrades", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ArenaEquity_BotKey_Day",
                table: "ArenaEquity",
                columns: new[] { "BotKey", "Day" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArenaTrades_BotKey_Status",
                table: "ArenaTrades",
                columns: new[] { "BotKey", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ArenaEquity");

            migrationBuilder.DropTable(
                name: "ArenaTrades");
        }
    }
}
