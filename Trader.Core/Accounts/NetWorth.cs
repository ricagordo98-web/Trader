using Trader.Core.Journal;

namespace Trader.Core.Accounts;

public sealed record NetWorthItem(string Label, double Value, bool IsBetting);

public sealed record NetWorthSummary(string Currency, double Total, IReadOnlyList<NetWorthItem> Items, double BettingShare, int SkippedAccounts);

public static class NetWorthCalculator
{
    public const double BettingShareWarning = 0.10;

    public static NetWorthSummary? Calculate(IReadOnlyList<TradingAccountDto> accounts, IReadOnlyList<JournalTradeDto> openTrades, IReadOnlyDictionary<string, double?> prices, double bettingBalance)
    {
        List<TradingAccountDto> real = accounts.Where(a => !a.IsDemo && !a.Archived).ToList();

        if (real.Count == 0 && bettingBalance <= 0)
        {
            return null;
        }

        string currency = real.FirstOrDefault()?.Currency ?? "EUR";
        List<NetWorthItem> items = [];
        int skipped = 0;

        foreach (TradingAccountDto account in real)
        {
            if (!string.Equals(account.Currency, currency, StringComparison.OrdinalIgnoreCase))
            {
                skipped++;
                continue;
            }

            double unrealized = openTrades.Where(t => t.AccountId == account.Id).Sum(t => Unrealized(t, prices));
            items.Add(new NetWorthItem($"{account.Name}", account.Summary.Balance + unrealized, false));
        }

        if (bettingBalance > 0)
        {
            items.Add(new NetWorthItem("Apostas", bettingBalance, true));
        }

        double total = items.Sum(i => i.Value);
        double betting = items.Where(i => i.IsBetting).Sum(i => i.Value);

        return new NetWorthSummary(currency, total, items, total > 0 ? betting / total : 0, skipped);
    }

    public static double Unrealized(JournalTradeDto trade, IReadOnlyDictionary<string, double?> prices)
    {
        if (trade.Status != TradeStatus.Open || prices.GetValueOrDefault(trade.Symbol) is not { } price)
        {
            return 0;
        }

        double sign = trade.Direction == Models.TradeDirection.Buy ? 1 : -1;
        return sign * (price - trade.EntryPrice) * trade.Quantity * trade.FxRate;
    }
}
