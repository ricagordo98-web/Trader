using Trader.Core.Backtesting;
using Trader.Core.Models;
using Trader.Core.TradingSystem;

namespace Trader.Core.Arena;

public sealed record ArenaIndicators(double[] Ema20, double[] Ema50, double[] Ema200, double[] Rsi, double[] Atr)
{
    public static ArenaIndicators Compute(IReadOnlyList<Candle> candles)
    {
        List<double> closes = candles.Select(c => c.Close).ToList();
        return new ArenaIndicators(
            SimpleIndicators.Ema(closes, 20),
            SimpleIndicators.Ema(closes, 50),
            SimpleIndicators.Ema(closes, 200),
            SimpleIndicators.Rsi(closes),
            SimpleIndicators.Atr(candles));
    }
}

public static class ArenaMath
{
    public static int Sign(TradeDirection direction) => direction == TradeDirection.Buy ? 1 : -1;

    public static double Quantity(double equity, double stopDistance, double entry)
    {
        if (equity <= 0 || stopDistance <= 0 || entry <= 0)
        {
            return 0;
        }

        double byRisk = equity * ArenaRules.RiskPercent / 100 / stopDistance;
        double byNotional = equity * ArenaRules.MaxNotionalMultiple / entry;
        return Math.Min(byRisk, byNotional);
    }

    public static (double Price, string Reason)? ExitOnBar(TradeDirection direction, double stopLoss, double? takeProfit, Candle bar)
    {
        bool buy = direction == TradeDirection.Buy;
        bool stopHit = buy ? bar.Low <= stopLoss : bar.High >= stopLoss;

        if (stopHit)
        {
            return (buy ? Math.Min(stopLoss, bar.Open) : Math.Max(stopLoss, bar.Open), ArenaExitReasons.Stop);
        }

        if (takeProfit is { } target && (buy ? bar.High >= target : bar.Low <= target))
        {
            return (buy ? Math.Max(target, bar.Open) : Math.Min(target, bar.Open), ArenaExitReasons.Target);
        }

        return null;
    }

    public static double NetPnl(TradeDirection direction, double entry, double exit, double quantity, AssetClass assetClass, double daysHeld, CostModel costs) =>
        Sign(direction) * (exit - entry) * quantity - entry * quantity * costs.CostPercent(assetClass, daysHeld) / 100;

    public static IReadOnlyList<Candle> CompletedBars(IReadOnlyList<Candle> candles, AssetClass assetClass, DateTimeOffset now)
    {
        bool roundTheClock = assetClass is AssetClass.Forex or AssetClass.Crypto;
        DateTime today = now.UtcDateTime.Date;

        return candles
            .Where(c => roundTheClock ? c.Time.AddDays(1) <= now : c.Time.UtcDateTime.Date < today)
            .ToList();
    }

    public static double MaxDrawdownPercent(IReadOnlyList<double> equity)
    {
        double peak = double.MinValue;
        double worst = 0;

        foreach (double value in equity)
        {
            peak = Math.Max(peak, value);

            if (peak > 0)
            {
                worst = Math.Max(worst, (peak - value) / peak * 100);
            }
        }

        return worst;
    }

    public static IReadOnlyList<ArenaEquityPoint> Downsample(IReadOnlyList<ArenaEquityPoint> points, int max)
    {
        if (points.Count <= max)
        {
            return points;
        }

        double step = (points.Count - 1) / (double)(max - 1);
        return Enumerable.Range(0, max).Select(i => points[(int)Math.Round(i * step)]).ToList();
    }

    public static void Shuffle<T>(IList<T> items, Random random)
    {
        for (int i = items.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }

    public static int Seed(string text) => text.Aggregate(17, (hash, c) => unchecked(hash * 31 + c));
}

public static class ArenaSignals
{
    private const int SetupLookback = 20;
    private const double RsiLevel = 30;

    public static ArenaSignal? Evaluate(ArenaBot bot, IReadOnlyList<Candle> candles, int i, ArenaIndicators indicators, Random random)
    {
        if (i < 1 || i >= candles.Count || indicators.Atr[i] <= 0)
        {
            return null;
        }

        double atr = indicators.Atr[i];
        double stop = bot.StopAtr * atr;
        double? target = bot.TargetAtr * atr;

        switch (bot.Kind)
        {
            case ArenaBotKind.Random:
                if (random.NextDouble() >= ArenaRules.RandomEntryProbability)
                {
                    return null;
                }

                TradeDirection randomDirection = random.Next(2) == 0 ? TradeDirection.Buy : TradeDirection.Sell;
                return new ArenaSignal(randomDirection, 0, "Entrada ao acaso.", stop, target, bot.MaxBars);

            case ArenaBotKind.Setup when i >= SetupLookback:
                SetupStrategy strategy = new() { Entry = bot.Setup, LongOnly = false, Lookback = SetupLookback, RsiLevel = RsiLevel };
                TradeDirection? direction = SetupBacktester.Signal(strategy, candles, i, indicators.Ema20, indicators.Ema50, indicators.Ema200, indicators.Rsi, SetupLookback);
                return direction is { } setupDirection
                    ? new ArenaSignal(setupDirection, 0, $"Sinal de {bot.Name.ToLowerInvariant()}.", stop, target, bot.MaxBars)
                    : null;

            case ArenaBotKind.Momentum when i >= ArenaRules.MomentumLookback:
                if (candles[i].Time.UtcDateTime.Month == candles[i - 1].Time.UtcDateTime.Month)
                {
                    return null;
                }

                double past = candles[i - ArenaRules.MomentumLookback].Close;
                double recent = candles[i - ArenaRules.MomentumSkip].Close;

                if (past <= 0 || recent <= 0)
                {
                    return null;
                }

                double change = recent / past - 1;
                return change == 0
                    ? null
                    : new ArenaSignal(
                        change > 0 ? TradeDirection.Buy : TradeDirection.Sell,
                        Math.Abs(change),
                        $"Retorno 12-1 meses de {(change * 100).ToString("+0.0;-0.0", System.Globalization.CultureInfo.GetCultureInfo("pt-PT"))}%.",
                        stop,
                        target,
                        bot.MaxBars);

            default:
                return null;
        }
    }
}
