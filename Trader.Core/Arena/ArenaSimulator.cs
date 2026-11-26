using System.Globalization;
using Trader.Core.Backtesting;
using Trader.Core.Models;
using Trader.Core.TradingSystem;

namespace Trader.Core.Arena;

public static class ArenaSimulator
{
    private const int MaxCurvePoints = 300;
    private const int RecentTrades = 40;

    private static readonly IReadOnlyList<string> Notes =
    [
        "Só correm aqui os robôs de regras. O LLM e o \"Segue o modelo\" só existem em tempo real: no passado o LLM já conhece o que aconteceu e faria batota.",
        "Entradas na abertura do dia seguinte ao sinal; se o stop e o alvo forem tocados no mesmo dia, conta o stop (pessimista). Aberturas em gap saem ao preço da abertura.",
        "Custos da app: spread de ida e volta por classe de ativo mais financiamento noturno do CFD por cada dia de calendário em posição.",
        "A watchlist é feita de ativos que hoje são grandes e conhecidos (viés de sobrevivência): as compras de ações saem favorecidas no passado.",
        "Nenhuma regra foi ajustada para este histórico. Se mexeres nas regras até isto ficar bonito, o resultado deixa de valer."
    ];

    public static ArenaHistoryResult RunHistory(IReadOnlyList<ArenaSeries> series, CostModel costs, DateTimeOffset generatedAt)
    {
        ArenaSeries? benchmark = series.FirstOrDefault(s => s.Symbol == ArenaRules.BenchmarkSymbol);

        if (benchmark is null || benchmark.Candles.Count <= ArenaRules.Warmup + 1)
        {
            return new ArenaHistoryResult(generatedAt, generatedAt, generatedAt, 0, [], ["Sem histórico suficiente do SPY para correr a arena."]);
        }

        List<Prepared> prepared = series
            .Where(s => s.Candles.Count > ArenaRules.Warmup + 1)
            .Select(Prepared.From)
            .ToList();

        DateOnly start = Day(benchmark.Candles[ArenaRules.Warmup].Time);
        List<DateOnly> days = prepared.SelectMany(p => p.Index.Keys).Where(d => d >= start).Distinct().Order().ToList();

        List<ArenaBotResult> bots = ArenaBots.All
            .Where(b => b.RunsOnHistory)
            .Select(b => b.Kind == ArenaBotKind.BuyAndHold ? BuyAndHold(b, benchmark, costs) : Simulate(b, prepared, days, costs))
            .ToList();

        return new ArenaHistoryResult(
            generatedAt,
            benchmark.Candles[ArenaRules.Warmup].Time,
            benchmark.Candles[^1].Time,
            prepared.Count,
            ArenaVerdictCalculator.Apply(bots),
            Notes);
    }

    private static ArenaBotResult Simulate(ArenaBot bot, IReadOnlyList<Prepared> universe, IReadOnlyList<DateOnly> days, CostModel costs)
    {
        Random random = new(ArenaMath.Seed(bot.Key));
        double equity = ArenaRules.StartCapital;
        List<Pending> pending = [];
        List<Position> open = [];
        List<ArenaTradeView> closed = [];
        List<double> results = [];
        List<ArenaEquityPoint> curve = [];

        foreach (DateOnly day in days)
        {
            foreach (Pending order in pending.ToList())
            {
                if (order.Series.Index.TryGetValue(day, out int index))
                {
                    pending.Remove(order);
                    Candle bar = order.Series.Candles[index];
                    double quantity = ArenaMath.Quantity(equity, order.Signal.StopDistance, bar.Open);

                    if (quantity > 0)
                    {
                        int sign = ArenaMath.Sign(order.Signal.Direction);
                        open.Add(new Position(
                            order.Series,
                            order.Signal,
                            index,
                            bar.Time,
                            bar.Open,
                            quantity,
                            bar.Open - sign * order.Signal.StopDistance,
                            order.Signal.TargetDistance is { } target ? bar.Open + sign * target : null)
                        { LastPrice = bar.Open });
                    }
                }
                else if (day.DayNumber - order.Day.DayNumber > ArenaRules.PendingExpiryDays)
                {
                    pending.Remove(order);
                }
            }

            foreach (Position position in open.ToList())
            {
                if (!position.Series.Index.TryGetValue(day, out int index) || index < position.EntryIndex)
                {
                    continue;
                }

                Candle bar = position.Series.Candles[index];
                position.LastPrice = bar.Close;
                (double Price, string Reason)? exit = ArenaMath.ExitOnBar(position.Signal.Direction, position.StopLoss, position.TakeProfit, bar);

                if (exit is null && index - position.EntryIndex + 1 >= position.Signal.MaxBars)
                {
                    exit = (bar.Close, ArenaExitReasons.Time);
                }

                if (exit is { } done)
                {
                    double daysHeld = (bar.Time - position.EntryTime).TotalDays;
                    double net = ArenaMath.NetPnl(position.Signal.Direction, position.Entry, done.Price, position.Quantity, position.Series.Series.AssetClass, daysHeld, costs);
                    double risk = position.Quantity * position.Signal.StopDistance;
                    double r = risk > 0 ? net / risk : 0;

                    equity += net;
                    results.Add(r);
                    closed.Add(View(position, bar.Time, done.Price, net, r, done.Reason));
                    open.Remove(position);
                }
            }

            double unrealized = open.Sum(p => ArenaMath.Sign(p.Signal.Direction) * (p.LastPrice - p.Entry) * p.Quantity);
            curve.Add(new ArenaEquityPoint(new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), equity + unrealized));

            int free = ArenaRules.MaxOpenPositions - open.Count - pending.Count;

            if (free <= 0)
            {
                continue;
            }

            HashSet<string> busy = open.Select(p => p.Series.Series.Symbol).Concat(pending.Select(p => p.Series.Series.Symbol)).ToHashSet();
            List<Pending> candidates = [];

            foreach (Prepared series in universe)
            {
                if (busy.Contains(series.Series.Symbol) || !series.Index.TryGetValue(day, out int index) || index < ArenaRules.Warmup)
                {
                    continue;
                }

                if (ArenaSignals.Evaluate(bot, series.Candles, index, series.Indicators, random) is { } signal)
                {
                    candidates.Add(new Pending(series, signal, day));
                }
            }

            if (bot.Kind == ArenaBotKind.Momentum)
            {
                candidates = candidates.OrderByDescending(c => c.Signal.Score).ToList();
            }
            else
            {
                ArenaMath.Shuffle(candidates, random);
            }

            pending.AddRange(candidates.Take(free));
        }

        double final = curve.Count > 0 ? curve[^1].Equity : equity;

        return new ArenaBotResult(
            bot.Key,
            bot.Name,
            bot.Description,
            bot.Kind,
            final,
            (final / ArenaRules.StartCapital - 1) * 100,
            ArenaMath.MaxDrawdownPercent(curve.Select(c => c.Equity).ToList()),
            SystemStatistics.Group(bot.Name, results),
            string.Empty,
            string.Empty,
            ArenaMath.Downsample(curve, MaxCurvePoints),
            open.Select(p => View(p, null, null, null, null, null)).ToList(),
            closed.AsEnumerable().Reverse().Take(RecentTrades).ToList());
    }

    private static ArenaBotResult BuyAndHold(ArenaBot bot, ArenaSeries benchmark, CostModel costs)
    {
        IReadOnlyList<Candle> candles = benchmark.Candles;
        double entry = candles[ArenaRules.Warmup].Open;
        double invested = ArenaRules.StartCapital * (1 - costs.RoundTripPercent(benchmark.AssetClass) / 100);
        List<ArenaEquityPoint> curve = candles
            .Skip(ArenaRules.Warmup)
            .Select(c => new ArenaEquityPoint(c.Time, invested * c.Close / entry))
            .ToList();
        double final = curve[^1].Equity;

        return new ArenaBotResult(
            bot.Key,
            bot.Name,
            bot.Description,
            bot.Kind,
            final,
            (final / ArenaRules.StartCapital - 1) * 100,
            ArenaMath.MaxDrawdownPercent(curve.Select(c => c.Equity).ToList()),
            SystemStatistics.Group(bot.Name, []),
            string.Empty,
            string.Empty,
            ArenaMath.Downsample(curve, MaxCurvePoints),
            [],
            []);
    }

    private static ArenaTradeView View(Position position, DateTimeOffset? exitTime, double? exit, double? net, double? r, string? reason) => new(
        position.Series.Series.Symbol,
        position.Series.Series.Name,
        position.Signal.Direction,
        exitTime is null ? ArenaTradeStatus.Open : ArenaTradeStatus.Closed,
        position.EntryTime,
        exitTime,
        position.Entry,
        exit,
        position.StopLoss,
        position.TakeProfit,
        position.LastPrice,
        net,
        r,
        reason,
        position.Signal.Reason);

    private static DateOnly Day(DateTimeOffset time) => DateOnly.FromDateTime(time.UtcDateTime);

    private sealed record Prepared(ArenaSeries Series, IReadOnlyList<Candle> Candles, Dictionary<DateOnly, int> Index, ArenaIndicators Indicators)
    {
        public static Prepared From(ArenaSeries series)
        {
            Dictionary<DateOnly, int> index = [];

            for (int i = 0; i < series.Candles.Count; i++)
            {
                index.TryAdd(Day(series.Candles[i].Time), i);
            }

            return new Prepared(series, series.Candles, index, ArenaIndicators.Compute(series.Candles));
        }
    }

    private sealed record Pending(Prepared Series, ArenaSignal Signal, DateOnly Day);

    private sealed record Position(Prepared Series, ArenaSignal Signal, int EntryIndex, DateTimeOffset EntryTime, double Entry, double Quantity, double StopLoss, double? TakeProfit)
    {
        public double LastPrice { get; set; }
    }
}

public static class ArenaVerdictCalculator
{
    private const double Z = 1.96;
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-PT");

    public static IReadOnlyList<ArenaBotResult> Apply(IReadOnlyList<ArenaBotResult> bots)
    {
        ArenaBotResult? control = bots.FirstOrDefault(b => b.Kind == ArenaBotKind.Random);

        return bots.Select(bot =>
        {
            (string verdict, string text) = bot.Kind switch
            {
                ArenaBotKind.BuyAndHold => (ArenaVerdicts.Reference, "Referência: comprar o índice e esquecer."),
                ArenaBotKind.Random => (ArenaVerdicts.Control, "Controlo: entradas ao acaso com as mesmas saídas e custos."),
                _ => Compare(bot.Stats, control?.Stats)
            };

            return bot with { Verdict = verdict, VerdictText = text };
        }).ToList();
    }

    public static (string Verdict, string Text) Compare(PerformanceGroup bot, PerformanceGroup? control)
    {
        if (control is null || bot.Count < ArenaRules.MinTradesForVerdict || control.Count < ArenaRules.MinTradesForVerdict
            || bot.AverageR is not { } mean || control.AverageR is not { } controlMean
            || bot.CiLow is not { } low || bot.CiHigh is not { } high || control.CiLow is not { } controlLow || control.CiHigh is not { } controlHigh)
        {
            return (ArenaVerdicts.Small, $"Só {bot.Count} trades fechadas: são precisas pelo menos {ArenaRules.MinTradesForVerdict} (e outras tantas do Aleatório) para comparar.");
        }

        double se = (high - low) / (2 * Z);
        double controlSe = (controlHigh - controlLow) / (2 * Z);
        double difference = mean - controlMean;
        double margin = Z * Math.Sqrt(se * se + controlSe * controlSe);
        string diff = difference.ToString("+0.00;-0.00", Pt);

        return difference - margin > 0
            ? (ArenaVerdicts.Better, $"Bate o Aleatório por {diff} R por trade, e a diferença não é sorte (95%).")
            : difference + margin < 0
                ? (ArenaVerdicts.Worse, $"Pior que o Aleatório ({diff} R por trade). Entrar ao acaso teria sido melhor.")
                : (ArenaVerdicts.NoEdge, $"Diferença de {diff} R por trade face ao Aleatório, dentro do que a sorte explica. Sem vantagem provada.");
    }
}
