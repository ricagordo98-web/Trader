using FluentAssertions;
using Trader.Core.Arena;
using Trader.Core.Backtesting;
using Trader.Core.Models;
using Trader.Core.TradingSystem;

namespace Trader.Tests;

public class ArenaTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 5, 14, 30, 0, TimeSpan.Zero);
    private static readonly CostModel NoCosts = new()
    {
        StockRoundTripPercent = 0,
        EtfRoundTripPercent = 0,
        CommodityRoundTripPercent = 0,
        ForexRoundTripPercent = 0,
        CryptoRoundTripPercent = 0,
        IndexRoundTripPercent = 0,
        OvernightPercentPerDay = 0
    };

    private static Candle Bar(int day, double open, double high, double low, double close) =>
        new(Start.AddDays(day), open, high, low, close, 1000);

    private static List<Candle> Trend(int count, double start, double step, DateTimeOffset? from = null) =>
        Enumerable.Range(0, count)
            .Select(i =>
            {
                double close = start + step * i + Math.Sin(i / 3.0) * start * 0.01;
                return new Candle((from ?? Start).AddDays(i), close - step / 2, close + start * 0.01, close - start * 0.01, close, 1000);
            })
            .ToList();

    [Fact]
    public void ExitOnBar_StopAndTargetSameBar_ExitsAtStop()
    {
        (double Price, string Reason)? exit = ArenaMath.ExitOnBar(TradeDirection.Buy, 95, 110, Bar(0, 100, 115, 90, 100));

        exit.Should().Be((95d, ArenaExitReasons.Stop));
    }

    [Fact]
    public void ExitOnBar_GapThroughStop_ExitsAtOpen()
    {
        (double Price, string Reason)? exit = ArenaMath.ExitOnBar(TradeDirection.Sell, 105, 90, Bar(0, 108, 109, 104, 107));

        exit.Should().Be((108d, ArenaExitReasons.Stop));
    }

    [Fact]
    public void Quantity_RiskOnePercent_CappedByNotional()
    {
        ArenaMath.Quantity(10_000, 2, 100).Should().BeApproximately(50, 1e-9);
        ArenaMath.Quantity(10_000, 0.1, 100).Should().BeApproximately(200, 1e-9);
    }

    [Fact]
    public void NetPnl_SubtractsRoundTripAndFinancing()
    {
        CostModel costs = new() { StockRoundTripPercent = 0.1, OvernightPercentPerDay = 0.015 };

        double net = ArenaMath.NetPnl(TradeDirection.Buy, 100, 104, 50, AssetClass.Stock, 10, costs);

        net.Should().BeApproximately(200 - 5000 * 0.25 / 100, 1e-9);
    }

    [Fact]
    public void CompletedBars_ExcludesTodaysStockBarAndUnfinishedCryptoBar()
    {
        DateTimeOffset now = new(2026, 1, 10, 6, 0, 0, TimeSpan.Zero);
        List<Candle> stock = [new(new DateTimeOffset(2026, 1, 9, 14, 30, 0, TimeSpan.Zero), 1, 1, 1, 1, 1), new(new DateTimeOffset(2026, 1, 10, 14, 30, 0, TimeSpan.Zero), 1, 1, 1, 1, 1)];
        List<Candle> crypto = [new(new DateTimeOffset(2026, 1, 9, 0, 0, 0, TimeSpan.Zero), 1, 1, 1, 1, 1), new(new DateTimeOffset(2026, 1, 10, 0, 0, 0, TimeSpan.Zero), 1, 1, 1, 1, 1)];

        ArenaMath.CompletedBars(stock, AssetClass.Stock, now).Should().HaveCount(1);
        ArenaMath.CompletedBars(crypto, AssetClass.Crypto, now).Should().HaveCount(1);
    }

    [Fact]
    public void Advance_PendingTrade_FillsAtNextOpenAndClosesOnStop()
    {
        ArenaTrade trade = new()
        {
            BotKey = ArenaBots.Breakout,
            Symbol = "AAA",
            AssetClass = AssetClass.Stock,
            Direction = TradeDirection.Buy,
            SignalBarTime = Start,
            DecidedAt = Start.AddHours(16),
            StopDistance = 2,
            TargetDistance = 3,
            MaxBars = 10,
            Status = ArenaTradeStatus.Pending
        };
        List<Candle> candles = [Bar(0, 99, 101, 98, 100), Bar(1, 100, 101, 99.5, 100.5), Bar(2, 100, 100.5, 97, 97.5)];

        ArenaLive.Advance(trade, candles, 10_000, NoCosts, Start.AddDays(3));

        trade.Status.Should().Be(ArenaTradeStatus.Closed);
        trade.EntryPrice.Should().Be(100);
        trade.Quantity.Should().BeApproximately(50, 1e-9);
        trade.ExitPrice.Should().Be(98);
        trade.ExitReason.Should().Be(ArenaExitReasons.Stop);
        trade.NetR.Should().BeApproximately(-1, 1e-9);
    }

    [Fact]
    public void Advance_RunsInSteps_ExitsOnTimeAfterMaxBars()
    {
        ArenaTrade trade = new()
        {
            Symbol = "AAA",
            AssetClass = AssetClass.Stock,
            Direction = TradeDirection.Sell,
            SignalBarTime = Start,
            DecidedAt = Start,
            StopDistance = 5,
            TargetDistance = 10,
            MaxBars = 3,
            Status = ArenaTradeStatus.Pending
        };
        List<Candle> candles = [Bar(0, 100, 101, 99, 100), Bar(1, 100, 101, 99, 100), Bar(2, 100, 101, 98, 99), Bar(3, 99, 100, 97, 98), Bar(4, 98, 99, 97, 97)];

        ArenaLive.Advance(trade, candles.Take(3).ToList(), 10_000, NoCosts, Start.AddDays(3));
        trade.Status.Should().Be(ArenaTradeStatus.Open);
        trade.BarsHeld.Should().Be(2);

        ArenaLive.Advance(trade, candles, 10_000, NoCosts, Start.AddDays(5));
        trade.Status.Should().Be(ArenaTradeStatus.Closed);
        trade.ExitReason.Should().Be(ArenaExitReasons.Time);
        trade.ExitPrice.Should().Be(98);
        trade.NetR.Should().BeApproximately(2.0 / 5, 1e-9);
    }

    [Fact]
    public void Advance_BuyAndHold_NeverStopsOut()
    {
        ArenaTrade trade = new() { Symbol = "SPY", AssetClass = AssetClass.Etf, Direction = TradeDirection.Buy, SignalBarTime = Start, DecidedAt = Start, StopDistance = 0, MaxBars = int.MaxValue, Status = ArenaTradeStatus.Pending };
        List<Candle> candles = [Bar(0, 100, 100, 100, 100), Bar(1, 100, 101, 50, 60), Bar(2, 60, 70, 55, 66)];

        ArenaLive.Advance(trade, candles, 10_000, NoCosts, Start.AddDays(3));

        trade.Status.Should().Be(ArenaTradeStatus.Open);
        trade.Quantity.Should().BeApproximately(100, 1e-9);
        ArenaLive.UnrealizedPnl(trade).Should().BeApproximately(-3400, 1e-9);
    }

    [Fact]
    public void Advance_PendingWithoutPrice_CancelledAfterExpiry()
    {
        ArenaTrade trade = new() { Symbol = "AAA", SignalBarTime = Start, DecidedAt = Start, StopDistance = 1, MaxBars = 10, Status = ArenaTradeStatus.Pending };

        ArenaLive.Advance(trade, [Bar(0, 1, 1, 1, 1)], 10_000, NoCosts, Start.AddDays(30));

        trade.Status.Should().Be(ArenaTradeStatus.Cancelled);
    }

    [Fact]
    public void Momentum_SignalsOnlyOnFirstBarOfMonth()
    {
        ArenaBot bot = ArenaBots.Find(ArenaBots.Momentum)!;
        List<Candle> candles = Trend(300, 100, 0.5, new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        ArenaIndicators indicators = ArenaIndicators.Compute(candles);
        Random random = new(1);

        List<int> signals = Enumerable.Range(ArenaRules.MomentumLookback, candles.Count - ArenaRules.MomentumLookback)
            .Where(i => ArenaSignals.Evaluate(bot, candles, i, indicators, random) is not null)
            .ToList();

        signals.Should().NotBeEmpty();
        signals.Should().OnlyContain(i => candles[i].Time.Month != candles[i - 1].Time.Month);
        ArenaSignals.Evaluate(bot, candles, signals[0], indicators, random)!.Direction.Should().Be(TradeDirection.Buy);
    }

    [Fact]
    public void RunHistory_RuleBotsOnly_DeterministicAndRanked()
    {
        List<ArenaSeries> series =
        [
            new("SPY", "S&P 500", AssetClass.Etf, Trend(500, 400, 0.4)),
            new("AAA", "Up", AssetClass.Stock, Trend(500, 50, 0.1)),
            new("BBB", "Down", AssetClass.Stock, Trend(500, 200, -0.2)),
            new("CCC", "Flat", AssetClass.Commodity, Trend(500, 80, 0))
        ];

        ArenaHistoryResult first = ArenaSimulator.RunHistory(series, new CostModel(), Start);
        ArenaHistoryResult second = ArenaSimulator.RunHistory(series, new CostModel(), Start);

        first.Bots.Select(b => b.Key).Should().BeEquivalentTo(ArenaBots.All.Where(b => b.RunsOnHistory).Select(b => b.Key));
        first.Bots.Should().NotContain(b => b.Kind == ArenaBotKind.LlmFilter || b.Kind == ArenaBotKind.LlmFree || b.Kind == ArenaBotKind.ModelFollower);
        first.Bots.Select(b => b.Equity).Should().Equal(second.Bots.Select(b => b.Equity));
        first.Bots.Single(b => b.Key == ArenaBots.BuyAndHold).Verdict.Should().Be(ArenaVerdicts.Reference);
        first.Bots.Single(b => b.Key == ArenaBots.Random).Verdict.Should().Be(ArenaVerdicts.Control);
        first.Bots.Single(b => b.Key == ArenaBots.BuyAndHold).ReturnPercent.Should().BeGreaterThan(0);
        first.Bots.Where(b => b.Kind == ArenaBotKind.Setup).Sum(b => b.Stats.Count).Should().BeGreaterThan(0);
    }

    [Fact]
    public void RunHistory_WithoutBenchmark_ReturnsNote()
    {
        ArenaHistoryResult result = ArenaSimulator.RunHistory([new("AAA", "A", AssetClass.Stock, Trend(400, 50, 0.1))], new CostModel(), Start);

        result.Bots.Should().BeEmpty();
        result.Notes.Should().ContainSingle();
    }

    [Fact]
    public void Compare_FewTrades_IsSmallSample()
    {
        PerformanceGroup bot = SystemStatistics.Group("Bot", Enumerable.Repeat(1.0, 10));
        PerformanceGroup control = SystemStatistics.Group("Random", Enumerable.Repeat(0.0, 100));

        ArenaVerdictCalculator.Compare(bot, control).Verdict.Should().Be(ArenaVerdicts.Small);
    }

    [Fact]
    public void Compare_ClearlyHigherMean_BeatsRandom_AndLowerIsWorse()
    {
        PerformanceGroup good = SystemStatistics.Group("Good", Enumerable.Range(0, 60).Select(i => i % 2 == 0 ? 1.5 : -0.5));
        PerformanceGroup bad = SystemStatistics.Group("Bad", Enumerable.Range(0, 60).Select(i => i % 2 == 0 ? 0.5 : -1.5));
        PerformanceGroup control = SystemStatistics.Group("Random", Enumerable.Range(0, 60).Select(i => i % 2 == 0 ? 1.0 : -1.0));

        ArenaVerdictCalculator.Compare(good, control).Verdict.Should().Be(ArenaVerdicts.Better);
        ArenaVerdictCalculator.Compare(bad, control).Verdict.Should().Be(ArenaVerdicts.Worse);
    }

    [Theory]
    [InlineData("{\"decisao\":\"aceitar\",\"motivo\":\"Tendência forte.\"}", true)]
    [InlineData("Aqui vai: {\"decisao\":\"Recusar\",\"motivo\":\"Contra a tendência.\"} fim", false)]
    public void ParseFilter_ValidReply_ReturnsDecision(string reply, bool accept)
    {
        ArenaFilterDecision? decision = ArenaLlm.ParseFilter(reply);

        decision.Should().NotBeNull();
        decision!.Accept.Should().Be(accept);
        decision.Reason.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("não sei")]
    [InlineData("{\"decisao\":\"talvez\"}")]
    public void ParseFilter_InvalidReply_ReturnsNull(string? reply) =>
        ArenaLlm.ParseFilter(reply).Should().BeNull();

    [Fact]
    public void ParseFree_KeepsKnownSymbolsClampsLevelsAndLimitsCount()
    {
        const string reply = """
            {"trades":[
              {"simbolo":"aaa","direcao":"compra","stop_atr":0.2,"alvo_atr":20,"motivo":"Rompimento."},
              {"simbolo":"ZZZ","direcao":"venda","motivo":"Inventado."},
              {"simbolo":"AAA","direcao":"venda","motivo":"Repetido."},
              {"simbolo":"BBB","direcao":"lado","motivo":"Direção inválida."},
              {"simbolo":"CCC","direcao":"venda","motivo":"Fraqueza."},
              {"simbolo":"BBB","direcao":"venda","motivo":"Excede o máximo."}
            ]}
            """;

        IReadOnlyList<ArenaLlmTrade> trades = ArenaLlm.ParseFree(reply, ["AAA", "BBB", "CCC"], 2);

        trades.Should().HaveCount(2);
        trades[0].Should().Be(new ArenaLlmTrade("AAA", TradeDirection.Buy, ArenaLlm.MinStopAtr, ArenaLlm.MaxTargetAtr, "Rompimento."));
        trades[1].Symbol.Should().Be("CCC");
        trades[1].StopAtr.Should().Be(ArenaRules.DefaultStopAtr);
    }

    [Fact]
    public void Snapshot_DescribesAssetForPrompt()
    {
        List<Candle> candles = Trend(300, 100, 0.5);
        ArenaAssetSnapshot? snapshot = ArenaAssetSnapshot.From("AAA", "Alpha", AssetClass.Stock, candles, ArenaIndicators.Compute(candles), ["Resultados acima do esperado"]);

        snapshot.Should().NotBeNull();
        snapshot!.AboveEma200.Should().BeTrue();
        ArenaLlm.FilterPrompt(snapshot, TradeDirection.Buy, "Breakout").Should().Contain("COMPRA").And.Contain("AAA").And.Contain("Resultados acima do esperado");
    }
}
