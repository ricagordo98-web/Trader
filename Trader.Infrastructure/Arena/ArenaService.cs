using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Trader.Core.Abstractions;
using Trader.Core.Arena;
using Trader.Core.Backtesting;
using Trader.Core.Models;
using Trader.Core.TradingSystem;
using Trader.Infrastructure.Persistence;

namespace Trader.Infrastructure.Arena;

public sealed class ArenaService(
    TraderDbContext dbContext,
    IMarketDataService marketData,
    IArenaLlm llm,
    TimeProvider timeProvider,
    ILogger<ArenaService> logger) : IArenaService
{
    private const string HistoryKey = "arena.history";
    private const string LiveKey = "arena.live";
    private const string LiveRange = "2y";
    private const int RunFromHour = 7;
    private const int HeadlineDays = 3;
    private const int HeadlinesPerAsset = 3;
    private const int RecentTrades = 40;
    private const int MaxCurvePoints = 300;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-PT");
    private static readonly CostModel Costs = new();

    public async Task<ArenaLiveOverview> GetLiveAsync(CancellationToken cancellationToken)
    {
        ArenaLiveState? state = await LoadAsync<ArenaLiveState>(LiveKey, cancellationToken);
        List<ArenaTrade> trades = await dbContext.ArenaTrades.AsNoTracking().ToListAsync(cancellationToken);
        List<ArenaEquity> snapshots = await dbContext.ArenaEquity.AsNoTracking().ToListAsync(cancellationToken);

        List<ArenaBotResult> bots = ArenaBots.All.Select(bot =>
        {
            List<ArenaTrade> mine = trades.Where(t => t.BotKey == bot.Key).ToList();
            List<ArenaTrade> closed = mine.Where(t => t.Status == ArenaTradeStatus.Closed).OrderBy(t => t.ClosedAt).ToList();
            List<ArenaTrade> active = mine.Where(t => t.Status is ArenaTradeStatus.Pending or ArenaTradeStatus.Open).OrderBy(t => t.DecidedAt).ToList();
            double equity = ArenaRules.StartCapital + closed.Sum(t => t.NetPnl ?? 0) + active.Sum(ArenaLive.UnrealizedPnl);

            List<ArenaEquityPoint> curve = snapshots
                .Where(s => s.BotKey == bot.Key)
                .OrderBy(s => s.Day)
                .Select(s => new ArenaEquityPoint(new DateTimeOffset(s.Day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), s.Equity))
                .ToList();

            if (state is not null)
            {
                curve.Insert(0, new ArenaEquityPoint(state.StartedAt, ArenaRules.StartCapital));
            }

            return new ArenaBotResult(
                bot.Key,
                bot.Name,
                bot.Description,
                bot.Kind,
                equity,
                (equity / ArenaRules.StartCapital - 1) * 100,
                ArenaMath.MaxDrawdownPercent(curve.Select(c => c.Equity).ToList()),
                SystemStatistics.Group(bot.Name, closed.Select(t => t.NetR ?? 0)),
                string.Empty,
                string.Empty,
                ArenaMath.Downsample(curve, MaxCurvePoints),
                active.Select(ArenaLive.View).ToList(),
                closed.AsEnumerable().Reverse().Take(RecentTrades).Select(ArenaLive.View).ToList(),
                state?.BotNotes.GetValueOrDefault(bot.Key));
        }).ToList();

        return new ArenaLiveOverview(state?.StartedAt, state?.LastRunAt, llm.Name, llm.IsEnabled, ArenaVerdictCalculator.Apply(bots));
    }

    public Task<ArenaHistoryResult?> GetLastHistoryAsync(CancellationToken cancellationToken) =>
        LoadAsync<ArenaHistoryResult>(HistoryKey, cancellationToken);

    public async Task RunHistoryAsync(CancellationToken cancellationToken)
    {
        List<Instrument> instruments = await LoadInstrumentsAsync(cancellationToken);
        Dictionary<string, IReadOnlyList<Candle>> candles = await LoadCandlesAsync(instruments, ArenaRules.HistoryRange, cancellationToken);
        List<ArenaSeries> series = instruments
            .Where(i => candles.ContainsKey(i.Symbol))
            .Select(i => new ArenaSeries(i.Symbol, i.Name, i.AssetClass, candles[i.Symbol]))
            .ToList();

        ArenaHistoryResult result = await Task.Run(() => ArenaSimulator.RunHistory(series, Costs, timeProvider.GetUtcNow()), cancellationToken);
        await SaveAsync(HistoryKey, result, cancellationToken);
        logger.LogInformation("Arena history over {Symbols} symbols finished", result.Symbols);
    }

    public async Task RunLiveCycleAsync(bool force, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTime local = TimeZoneInfo.ConvertTime(now, timeProvider.LocalTimeZone).DateTime;
        DateOnly today = DateOnly.FromDateTime(local);
        ArenaLiveState state = await LoadAsync<ArenaLiveState>(LiveKey, cancellationToken) ?? new ArenaLiveState { StartedAt = now };

        if (!force && (state.LastRunDay == today || local.Hour < RunFromHour))
        {
            return;
        }

        List<Instrument> instruments = await LoadInstrumentsAsync(cancellationToken);
        Dictionary<string, IReadOnlyList<Candle>> raw = await LoadCandlesAsync(instruments, LiveRange, cancellationToken);
        Dictionary<string, Market> markets = instruments
            .Where(i => raw.ContainsKey(i.Symbol))
            .Select(i => new Market(i, ArenaMath.CompletedBars(raw[i.Symbol], i.AssetClass, now)))
            .Where(m => m.Candles.Count > 0)
            .ToDictionary(m => m.Instrument.Symbol);

        List<ArenaTrade> active = await dbContext.ArenaTrades
            .Where(t => t.Status == ArenaTradeStatus.Pending || t.Status == ArenaTradeStatus.Open)
            .ToListAsync(cancellationToken);
        Dictionary<string, double> realized = await RealizedAsync(cancellationToken);

        foreach (ArenaTrade trade in active.OrderBy(t => t.Status == ArenaTradeStatus.Pending))
        {
            if (markets.TryGetValue(trade.Symbol, out Market? market))
            {
                ArenaLive.Advance(trade, market.Candles, realized.GetValueOrDefault(trade.BotKey, ArenaRules.StartCapital), Costs, now);

                if (trade.Status == ArenaTradeStatus.Closed)
                {
                    realized[trade.BotKey] = realized.GetValueOrDefault(trade.BotKey, ArenaRules.StartCapital) + (trade.NetPnl ?? 0);
                }
            }
            else
            {
                ArenaLive.Advance(trade, [], ArenaRules.StartCapital, Costs, now);
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        List<Market> fresh = markets.Values
            .Where(m => !state.LastSignalBar.TryGetValue(m.Instrument.Symbol, out DateTimeOffset last) || m.Candles[^1].Time > last)
            .ToList();
        Dictionary<string, List<ArenaTrade>> busy = active
            .Where(t => t.Status is ArenaTradeStatus.Pending or ArenaTradeStatus.Open)
            .GroupBy(t => t.BotKey)
            .ToDictionary(g => g.Key, g => g.ToList());
        List<(Market Market, ArenaSignal Signal, ArenaBot Bot)> ruleSignals = [];

        foreach (ArenaBot bot in ArenaBots.All)
        {
            List<ArenaTrade> mine = busy.GetValueOrDefault(bot.Key) ?? [];
            int free = ArenaRules.MaxOpenPositions - mine.Count;
            HashSet<string> held = mine.Select(t => t.Symbol).ToHashSet();
            Random random = new(ArenaMath.Seed($"{bot.Key}:{today:yyyy-MM-dd}"));
            List<ArenaTrade> created = bot.Kind switch
            {
                ArenaBotKind.BuyAndHold => await BuyAndHoldAsync(bot, markets, now, cancellationToken),
                ArenaBotKind.Random or ArenaBotKind.Setup or ArenaBotKind.Momentum => RuleTrades(bot, fresh, held, free, random, now, ruleSignals),
                ArenaBotKind.ModelFollower => await ModelTradesAsync(bot, markets, held, free, state.LastRunAt ?? state.StartedAt, now, cancellationToken),
                ArenaBotKind.LlmFilter => await FilterTradesAsync(bot, ruleSignals, held, free, random, now, state, cancellationToken),
                ArenaBotKind.LlmFree => await FreeTradesAsync(bot, fresh, held, free, now, state, cancellationToken),
                _ => []
            };

            dbContext.ArenaTrades.AddRange(created);
        }

        foreach (Market market in fresh)
        {
            state.LastSignalBar[market.Instrument.Symbol] = market.Candles[^1].Time;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await SnapshotEquityAsync(today, cancellationToken);

        state.LastRunAt = now;
        state.LastRunDay = today;
        await SaveAsync(LiveKey, state, cancellationToken);
        logger.LogInformation("Arena live cycle done: {Fresh} symbols with new bars", fresh.Count);
    }

    private async Task<List<ArenaTrade>> BuyAndHoldAsync(ArenaBot bot, Dictionary<string, Market> markets, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await dbContext.ArenaTrades.AnyAsync(t => t.BotKey == bot.Key, cancellationToken) || !markets.TryGetValue(ArenaRules.BenchmarkSymbol, out Market? spy))
        {
            return [];
        }

        return [NewTrade(bot, spy, TradeDirection.Buy, 0, null, int.MaxValue, now, "Compra o SPY e mantém.")];
    }

    private static List<ArenaTrade> RuleTrades(
        ArenaBot bot,
        IReadOnlyList<Market> fresh,
        HashSet<string> held,
        int free,
        Random random,
        DateTimeOffset now,
        List<(Market Market, ArenaSignal Signal, ArenaBot Bot)> ruleSignals)
    {
        List<(Market Market, ArenaSignal Signal)> candidates = [];

        foreach (Market market in fresh)
        {
            if (market.Candles.Count <= ArenaRules.Warmup || ArenaSignals.Evaluate(bot, market.Candles, market.Candles.Count - 1, market.Indicators, random) is not { } signal)
            {
                continue;
            }

            if (bot.IsRuleCandidateSource)
            {
                ruleSignals.Add((market, signal, bot));
            }

            if (!held.Contains(market.Instrument.Symbol))
            {
                candidates.Add((market, signal));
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

        return candidates
            .Take(Math.Max(0, free))
            .Select(c => NewTrade(bot, c.Market, c.Signal.Direction, c.Signal.StopDistance, c.Signal.TargetDistance, c.Signal.MaxBars, now, c.Signal.Reason))
            .ToList();
    }

    private async Task<List<ArenaTrade>> ModelTradesAsync(
        ArenaBot bot,
        Dictionary<string, Market> markets,
        HashSet<string> held,
        int free,
        DateTimeOffset since,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (free <= 0)
        {
            return [];
        }

        List<Suggestion> suggestions = await dbContext.Suggestions
            .AsNoTracking()
            .Where(s => s.CreatedAt > since && s.CreatedAt <= now && s.Horizon == SuggestionHorizon.Swing && !s.IsShadow && s.Variant == "A")
            .OrderBy(s => s.CreatedAt)
            .ToListAsync(cancellationToken);
        List<ArenaTrade> created = [];

        foreach (Suggestion suggestion in suggestions)
        {
            double stop = Math.Abs(suggestion.Entry - suggestion.StopLoss);
            double target = Math.Abs(suggestion.TakeProfit - suggestion.Entry);

            if (created.Count >= free || held.Contains(suggestion.Symbol) || stop <= 0 || !markets.TryGetValue(suggestion.Symbol, out Market? market))
            {
                continue;
            }

            held.Add(suggestion.Symbol);
            created.Add(NewTrade(bot, market, suggestion.Direction, stop, target, ArenaRules.DefaultMaxBars, now, $"Sugestão do modelo com confiança de {suggestion.Confidence.ToString("P0", Pt)}."));
        }

        return created;
    }

    private async Task<List<ArenaTrade>> FilterTradesAsync(
        ArenaBot bot,
        List<(Market Market, ArenaSignal Signal, ArenaBot Bot)> ruleSignals,
        HashSet<string> held,
        int free,
        Random random,
        DateTimeOffset now,
        ArenaLiveState state,
        CancellationToken cancellationToken)
    {
        List<(Market Market, ArenaSignal Signal, ArenaBot Bot)> candidates = ruleSignals
            .Where(c => !held.Contains(c.Market.Instrument.Symbol))
            .GroupBy(c => c.Market.Instrument.Symbol)
            .Select(g => g.First())
            .ToList();

        if (free <= 0 || candidates.Count == 0)
        {
            state.BotNotes[bot.Key] = free <= 0 ? "Sem lugares livres: já tem 5 posições." : "Nenhum robô de regras deu sinal hoje.";
            return [];
        }

        if (!llm.IsEnabled)
        {
            state.BotNotes[bot.Key] = "Modelo local desligado: não decidiu hoje.";
            return [];
        }

        ArenaMath.Shuffle(candidates, random);
        List<ArenaTrade> created = [];
        int accepted = 0, rejected = 0, failed = 0;
        string? lastRejection = null;

        foreach ((Market market, ArenaSignal signal, ArenaBot source) in candidates.Take(ArenaLlm.MaxFilterCalls))
        {
            if (created.Count >= free)
            {
                break;
            }

            if (await SnapshotAsync(market, cancellationToken) is not { } snapshot)
            {
                continue;
            }

            string? reply = await llm.CompleteJsonAsync(ArenaLlm.FilterSystem, ArenaLlm.FilterPrompt(snapshot, signal.Direction, source.Name), cancellationToken);

            if (ArenaLlm.ParseFilter(reply) is not { } decision)
            {
                failed++;
                continue;
            }

            if (!decision.Accept)
            {
                rejected++;
                lastRejection = $"{market.Instrument.Symbol}: {decision.Reason}";
                continue;
            }

            accepted++;
            double atr = snapshot.Atr;
            created.Add(NewTrade(
                bot,
                market,
                signal.Direction,
                ArenaRules.DefaultStopAtr * atr,
                ArenaRules.DefaultTargetAtr * atr,
                ArenaRules.DefaultMaxBars,
                now,
                $"Sinal de {source.Name}. LLM: {decision.Reason}"));
        }

        state.BotNotes[bot.Key] = accepted + rejected == 0
            ? "Modelo local indisponível: não decidiu hoje."
            : $"Analisou {accepted + rejected} sinais: aceitou {accepted}, recusou {rejected}{(failed > 0 ? $", {failed} respostas inválidas" : string.Empty)}.{(lastRejection is null ? string.Empty : $" Última recusa: {lastRejection}")}";

        return created;
    }

    private async Task<List<ArenaTrade>> FreeTradesAsync(
        ArenaBot bot,
        IReadOnlyList<Market> fresh,
        HashSet<string> held,
        int free,
        DateTimeOffset now,
        ArenaLiveState state,
        CancellationToken cancellationToken)
    {
        if (free <= 0 || fresh.Count == 0)
        {
            state.BotNotes[bot.Key] = free <= 0 ? "Sem lugares livres: já tem 5 posições." : "Sem velas novas hoje.";
            return [];
        }

        if (!llm.IsEnabled)
        {
            state.BotNotes[bot.Key] = "Modelo local desligado: não decidiu hoje.";
            return [];
        }

        List<(Market Market, ArenaAssetSnapshot Snapshot)> shortlist = fresh
            .Where(m => !held.Contains(m.Instrument.Symbol))
            .Select(m => (Market: m, Snapshot: ArenaAssetSnapshot.From(m.Instrument.Symbol, m.Instrument.Name, m.Instrument.AssetClass, m.Candles, m.Indicators, [])))
            .Where(x => x.Snapshot is not null)
            .Select(x => (x.Market, Snapshot: x.Snapshot!))
            .OrderByDescending(x => x.Snapshot.MoveInAtr)
            .Take(ArenaLlm.FreeShortlist)
            .ToList();

        List<ArenaAssetSnapshot> assets = [];

        foreach ((Market market, ArenaAssetSnapshot snapshot) in shortlist)
        {
            assets.Add(snapshot with { Headlines = await HeadlinesAsync(market.Instrument.Symbol, now, cancellationToken) });
        }

        string? reply = await llm.CompleteJsonAsync(ArenaLlm.FreeSystem, ArenaLlm.FreePrompt(assets, free), cancellationToken);

        if (reply is null)
        {
            state.BotNotes[bot.Key] = "Modelo local indisponível: não decidiu hoje.";
            return [];
        }

        IReadOnlyList<ArenaLlmTrade> picks = ArenaLlm.ParseFree(reply, assets.Select(a => a.Symbol).ToList(), free);
        state.BotNotes[bot.Key] = picks.Count == 0
            ? $"Viu {assets.Count} ativos e decidiu não abrir nada."
            : $"Viu {assets.Count} ativos e abriu {picks.Count}: {string.Join(", ", picks.Select(p => p.Symbol))}.";

        return picks.Select(pick =>
        {
            (Market market, ArenaAssetSnapshot snapshot) = shortlist.First(s => s.Market.Instrument.Symbol == pick.Symbol);
            return NewTrade(bot, market, pick.Direction, pick.StopAtr * snapshot.Atr, pick.TargetAtr * snapshot.Atr, ArenaRules.DefaultMaxBars, now, $"LLM: {pick.Reason}");
        }).ToList();
    }

    private async Task<ArenaAssetSnapshot?> SnapshotAsync(Market market, CancellationToken cancellationToken) =>
        ArenaAssetSnapshot.From(
            market.Instrument.Symbol,
            market.Instrument.Name,
            market.Instrument.AssetClass,
            market.Candles,
            market.Indicators,
            await HeadlinesAsync(market.Instrument.Symbol, timeProvider.GetUtcNow(), cancellationToken));

    private async Task<IReadOnlyList<string>> HeadlinesAsync(string symbol, DateTimeOffset now, CancellationToken cancellationToken)
    {
        DateTimeOffset since = now.AddDays(-HeadlineDays);

        return await (
            from articleSymbol in dbContext.Set<ArticleSymbol>().AsNoTracking()
            join article in dbContext.Articles.AsNoTracking() on articleSymbol.ArticleId equals article.Id
            where articleSymbol.Symbol == symbol && article.PublishedAt >= since
            orderby article.PublishedAt descending
            select article.Title)
            .Take(HeadlinesPerAsset)
            .ToListAsync(cancellationToken);
    }

    private static ArenaTrade NewTrade(ArenaBot bot, Market market, TradeDirection direction, double stopDistance, double? targetDistance, int maxBars, DateTimeOffset now, string reason) => new()
    {
        BotKey = bot.Key,
        Symbol = market.Instrument.Symbol,
        Name = market.Instrument.Name,
        AssetClass = market.Instrument.AssetClass,
        Direction = direction,
        SignalBarTime = market.Candles[^1].Time,
        DecidedAt = now,
        StopDistance = stopDistance,
        TargetDistance = targetDistance,
        MaxBars = maxBars,
        Status = ArenaTradeStatus.Pending,
        Reason = reason.Length > 1000 ? reason[..999] + "…" : reason
    };

    private async Task<Dictionary<string, double>> RealizedAsync(CancellationToken cancellationToken)
    {
        List<(string BotKey, double Pnl)> closed = (await dbContext.ArenaTrades
            .AsNoTracking()
            .Where(t => t.Status == ArenaTradeStatus.Closed)
            .Select(t => new { t.BotKey, t.NetPnl })
            .ToListAsync(cancellationToken))
            .Select(t => (t.BotKey, t.NetPnl ?? 0))
            .ToList();

        return ArenaBots.All.ToDictionary(b => b.Key, b => ArenaRules.StartCapital + closed.Where(c => c.BotKey == b.Key).Sum(c => c.Pnl));
    }

    private async Task SnapshotEquityAsync(DateOnly today, CancellationToken cancellationToken)
    {
        Dictionary<string, double> realized = await RealizedAsync(cancellationToken);
        List<ArenaTrade> open = await dbContext.ArenaTrades.AsNoTracking().Where(t => t.Status == ArenaTradeStatus.Open).ToListAsync(cancellationToken);
        List<ArenaEquity> existing = await dbContext.ArenaEquity.Where(e => e.Day == today).ToListAsync(cancellationToken);

        foreach (ArenaBot bot in ArenaBots.All)
        {
            double equity = realized[bot.Key] + open.Where(t => t.BotKey == bot.Key).Sum(ArenaLive.UnrealizedPnl);
            ArenaEquity? row = existing.FirstOrDefault(e => e.BotKey == bot.Key);

            if (row is null)
            {
                dbContext.ArenaEquity.Add(new ArenaEquity { BotKey = bot.Key, Day = today, Equity = equity });
            }
            else
            {
                row.Equity = equity;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<List<Instrument>> LoadInstrumentsAsync(CancellationToken cancellationToken)
    {
        List<Instrument> instruments = await dbContext.Instruments.AsNoTracking().OrderBy(i => i.SortOrder).ToListAsync(cancellationToken);

        if (instruments.All(i => i.Symbol != ArenaRules.BenchmarkSymbol))
        {
            instruments.Add(new Instrument { Symbol = ArenaRules.BenchmarkSymbol, Name = "SPDR S&P 500 ETF", AssetClass = AssetClass.Etf });
        }

        return instruments;
    }

    private async Task<Dictionary<string, IReadOnlyList<Candle>>> LoadCandlesAsync(IReadOnlyList<Instrument> instruments, string range, CancellationToken cancellationToken)
    {
        using SemaphoreSlim throttle = new(4);

        Task<(string Symbol, IReadOnlyList<Candle>? Candles)>[] tasks = instruments
            .Select(async instrument =>
            {
                await throttle.WaitAsync(cancellationToken);

                try
                {
                    return (instrument.Symbol, (IReadOnlyList<Candle>?)await marketData.GetCandlesAsync(instrument.Symbol, "1d", range, cancellationToken));
                }
                catch (HttpRequestException ex)
                {
                    logger.LogWarning("Arena skipped {Symbol}: {Message}", instrument.Symbol, ex.Message);
                    return (instrument.Symbol, null);
                }
                finally
                {
                    throttle.Release();
                }
            })
            .ToArray();

        return (await Task.WhenAll(tasks))
            .Where(r => r.Candles is { Count: > 0 })
            .ToDictionary(r => r.Symbol, r => r.Candles!);
    }

    private async Task<T?> LoadAsync<T>(string key, CancellationToken cancellationToken) where T : class
    {
        string? json = await dbContext.AppSettings.AsNoTracking().Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync(cancellationToken);

        try
        {
            return json is null ? null : JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task SaveAsync<T>(string key, T value, CancellationToken cancellationToken)
    {
        string json = JsonSerializer.Serialize(value, JsonOptions);
        AppSetting? setting = await dbContext.AppSettings.FirstOrDefaultAsync(s => s.Key == key, cancellationToken);

        if (setting is null)
        {
            dbContext.AppSettings.Add(new AppSetting { Key = key, Value = json });
        }
        else
        {
            setting.Value = json;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private sealed class Market(Instrument instrument, IReadOnlyList<Candle> candles)
    {
        public Instrument Instrument { get; } = instrument;

        public IReadOnlyList<Candle> Candles { get; } = candles;

        public ArenaIndicators Indicators => _indicators ??= ArenaIndicators.Compute(Candles);

        private ArenaIndicators? _indicators;
    }
}
