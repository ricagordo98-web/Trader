using FluentAssertions;
using Trader.Core.Accounts;
using Trader.Core.Journal;
using Trader.Core.Models;

namespace Trader.Tests;

public class NetWorthTests
{
    private static TradingAccountDto Account(long id, string name, double balance, bool demo = false, string currency = "EUR") =>
        new(id, name, name, AccountPurpose.Swing, demo, currency, balance, false, new AccountSummary(balance, 0, 0, 0, 0, null));

    private static JournalTradeDto Open(long accountId, string symbol, TradeDirection direction, double entry, double quantity) => new(
        1, symbol, symbol, direction, DateTimeOffset.UtcNow, entry, quantity, null, null, 1, 0, "XTB", string.Empty, null, TradeStatus.Open,
        null, null, null, null, null, null, null, AccountId: accountId);

    [Fact]
    public void Calculate_ExcludesDemoAccounts_AddsUnrealizedResultOnceAndAddsTheBettingBalance()
    {
        List<TradingAccountDto> accounts = [Account(1, "Trading 212", 400), Account(2, "XTB", 100), Account(3, "XTB Demo", 10_000, demo: true)];
        List<JournalTradeDto> trades = [Open(1, "VWCE.DE", TradeDirection.Buy, 100, 2), Open(2, "AAPL", TradeDirection.Sell, 200, 0.5), Open(3, "SPY", TradeDirection.Buy, 500, 1)];
        Dictionary<string, double?> prices = new() { ["VWCE.DE"] = 110, ["AAPL"] = 190, ["SPY"] = 400 };

        NetWorthSummary summary = NetWorthCalculator.Calculate(accounts, trades, prices, 40)!;

        summary.Items.Should().HaveCount(3);
        summary.Items.Single(i => i.Label == "Trading 212").Value.Should().BeApproximately(420, 1e-9);
        summary.Items.Single(i => i.Label == "XTB").Value.Should().BeApproximately(105, 1e-9);
        summary.Total.Should().BeApproximately(420 + 105 + 40, 1e-9);
        summary.BettingShare.Should().BeApproximately(40 / 565.0, 1e-9);
    }

    [Fact]
    public void Calculate_WithOnlyDemoAccountsAndNoBetting_ReturnsNull() =>
        NetWorthCalculator.Calculate([Account(3, "XTB Demo", 10_000, demo: true)], [], new Dictionary<string, double?>(), 0).Should().BeNull();

    [Fact]
    public void Calculate_SkipsAccountsInAnotherCurrencyInsteadOfAddingApplesAndOranges()
    {
        NetWorthSummary summary = NetWorthCalculator.Calculate([Account(1, "T212", 400), Account(2, "Robinhood", 100, currency: "USD")], [], new Dictionary<string, double?>(), 0)!;

        summary.Total.Should().Be(400);
        summary.SkippedAccounts.Should().Be(1);
    }
}
