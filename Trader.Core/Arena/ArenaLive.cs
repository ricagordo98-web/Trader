using Trader.Core.Backtesting;
using Trader.Core.Models;

namespace Trader.Core.Arena;

public static class ArenaLive
{
    public static void Advance(ArenaTrade trade, IReadOnlyList<Candle> completed, double equity, CostModel costs, DateTimeOffset now)
    {
        if (trade.Status == ArenaTradeStatus.Pending && !Fill(trade, completed, equity, costs, now))
        {
            return;
        }

        if (trade.Status != ArenaTradeStatus.Open || trade.OpenedAt is not { } openedAt || trade.EntryPrice is not { } entry)
        {
            return;
        }

        int entryIndex = IndexOf(completed, openedAt);

        if (entryIndex < 0)
        {
            return;
        }

        for (int k = entryIndex + trade.BarsHeld; k < completed.Count; k++)
        {
            Candle bar = completed[k];
            trade.BarsHeld++;
            trade.LastPrice = bar.Close;

            if (trade.StopLoss is not { } stopLoss)
            {
                continue;
            }

            (double Price, string Reason)? exit = ArenaMath.ExitOnBar(trade.Direction, stopLoss, trade.TakeProfit, bar);

            if (exit is null && trade.BarsHeld >= trade.MaxBars)
            {
                exit = (bar.Close, ArenaExitReasons.Time);
            }

            if (exit is { } done)
            {
                double net = ArenaMath.NetPnl(trade.Direction, entry, done.Price, trade.Quantity, trade.AssetClass, (bar.Time - openedAt).TotalDays, costs);
                trade.Status = ArenaTradeStatus.Closed;
                trade.ClosedAt = bar.Time;
                trade.ExitPrice = done.Price;
                trade.ExitReason = done.Reason;
                trade.NetPnl = net;
                trade.NetR = trade.RiskAmount > 0 ? net / trade.RiskAmount : 0;
                return;
            }
        }
    }

    public static double UnrealizedPnl(ArenaTrade trade) =>
        trade is { Status: ArenaTradeStatus.Open, EntryPrice: { } entry, LastPrice: { } last }
            ? ArenaMath.Sign(trade.Direction) * (last - entry) * trade.Quantity
            : 0;

    private static bool Fill(ArenaTrade trade, IReadOnlyList<Candle> completed, double equity, CostModel costs, DateTimeOffset now)
    {
        Candle? bar = completed.FirstOrDefault(c => c.Time > trade.SignalBarTime && c.Open > 0);

        if (bar is null)
        {
            if ((now - trade.DecidedAt).TotalDays > ArenaRules.PendingExpiryDays + 3)
            {
                trade.Status = ArenaTradeStatus.Cancelled;
                trade.ExitReason = ArenaExitReasons.NoPrice;
            }

            return false;
        }

        bool buyAndHold = trade.StopDistance <= 0;
        double quantity = buyAndHold
            ? equity * (1 - costs.RoundTripPercent(trade.AssetClass) / 100) / bar.Open
            : ArenaMath.Quantity(equity, trade.StopDistance, bar.Open);

        if (quantity <= 0)
        {
            trade.Status = ArenaTradeStatus.Cancelled;
            return false;
        }

        int sign = ArenaMath.Sign(trade.Direction);
        trade.Status = ArenaTradeStatus.Open;
        trade.OpenedAt = bar.Time;
        trade.EntryPrice = bar.Open;
        trade.LastPrice = bar.Open;
        trade.Quantity = quantity;
        trade.RiskAmount = buyAndHold ? 0 : quantity * trade.StopDistance;
        trade.StopLoss = buyAndHold ? null : bar.Open - sign * trade.StopDistance;
        trade.TakeProfit = trade.TargetDistance is { } target ? bar.Open + sign * target : null;
        trade.BarsHeld = 0;
        return true;
    }

    private static int IndexOf(IReadOnlyList<Candle> candles, DateTimeOffset time)
    {
        for (int i = 0; i < candles.Count; i++)
        {
            if (candles[i].Time >= time)
            {
                return i;
            }
        }

        return -1;
    }

    public static ArenaTradeView View(ArenaTrade trade) => new(
        trade.Symbol,
        trade.Name,
        trade.Direction,
        trade.Status,
        trade.OpenedAt,
        trade.ClosedAt,
        trade.EntryPrice,
        trade.ExitPrice,
        trade.StopLoss,
        trade.TakeProfit,
        trade.LastPrice,
        trade.Status == ArenaTradeStatus.Open ? UnrealizedPnl(trade) : trade.NetPnl,
        trade.NetR,
        trade.ExitReason,
        trade.Reason);
}
