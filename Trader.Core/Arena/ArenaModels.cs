using Trader.Core.Models;
using Trader.Core.TradingSystem;

namespace Trader.Core.Arena;

public enum ArenaBotKind
{
    BuyAndHold,
    Random,
    Setup,
    Momentum,
    ModelFollower,
    LlmFilter,
    LlmFree
}

public enum ArenaTradeStatus
{
    Pending,
    Open,
    Closed,
    Cancelled
}

public sealed record ArenaBot(
    string Key,
    string Name,
    string Description,
    ArenaBotKind Kind,
    SetupEntryRule Setup = SetupEntryRule.None,
    double StopAtr = ArenaRules.DefaultStopAtr,
    double? TargetAtr = ArenaRules.DefaultTargetAtr,
    int MaxBars = ArenaRules.DefaultMaxBars)
{
    public bool RunsOnHistory => Kind is ArenaBotKind.BuyAndHold or ArenaBotKind.Random or ArenaBotKind.Setup or ArenaBotKind.Momentum;

    public bool IsRuleCandidateSource => Kind is ArenaBotKind.Setup or ArenaBotKind.Momentum;
}

public static class ArenaRules
{
    public const double StartCapital = 10_000;
    public const double RiskPercent = 1;
    public const double MaxNotionalMultiple = 2;
    public const int MaxOpenPositions = 5;
    public const double DefaultStopAtr = 2;
    public const double DefaultTargetAtr = 3;
    public const int DefaultMaxBars = 10;
    public const double RandomEntryProbability = 0.01;
    public const int Warmup = 252;
    public const int MomentumLookback = 252;
    public const int MomentumSkip = 21;
    public const int PendingExpiryDays = 5;
    public const int MinTradesForVerdict = 30;
    public const string BenchmarkSymbol = "SPY";
    public const string HistoryRange = "5y";
}

public static class ArenaBots
{
    public const string BuyAndHold = "buyhold";
    public const string Random = "random";
    public const string Pullback = "pullback";
    public const string Breakout = "breakout";
    public const string Rsi = "rsi";
    public const string MovingAverageCross = "macross";
    public const string Momentum = "momentum";
    public const string Model = "model";
    public const string LlmFilter = "llm-filter";
    public const string LlmFree = "llm-free";

    public static readonly IReadOnlyList<ArenaBot> All =
    [
        new(BuyAndHold, "Buy & Hold SPY", "Compra o SPY no primeiro dia e nunca vende. É a referência: se um robô não bate isto, mais valia comprar o índice.", ArenaBotKind.BuyAndHold),
        new(Random, "Aleatório", "Entra ao acaso (1% de hipótese por ativo e por dia, direção ao acaso) com as mesmas saídas e custos. É o controlo: quem não o bate, não tem vantagem.", ArenaBotKind.Random),
        new(Pullback, "Pullback na tendência", "Compra quando o preço recua até à média de 20 dias numa tendência de subida (e vende no caso inverso).", ArenaBotKind.Setup, SetupEntryRule.TrendPullback),
        new(Breakout, "Breakout", "Compra quando o fecho rompe o máximo dos últimos 20 dias (e vende quando rompe o mínimo).", ArenaBotKind.Setup, SetupEntryRule.Breakout),
        new(Rsi, "Reversão de RSI", "Compra quando o RSI sai da zona de sobrevenda (30) e vende quando sai da sobrecompra (70).", ArenaBotKind.Setup, SetupEntryRule.RsiReversal),
        new(MovingAverageCross, "Cruzamento de médias", "Compra quando a média de 20 dias cruza acima da de 50 (e vende no cruzamento inverso).", ArenaBotKind.Setup, SetupEntryRule.MovingAverageCross),
        new(Momentum, "Momentum 12-1", "No início de cada mês segue a direção do retorno dos últimos 12 meses (sem o último). Stop largo a 3 ATR, sem alvo, sai ao fim de 21 dias.", ArenaBotKind.Momentum, StopAtr: 3, TargetAtr: null, MaxBars: 21),
        new(Model, "Segue o modelo", "Faz as sugestões swing da Predição, com o stop e o alvo que o modelo propõe.", ArenaBotKind.ModelFollower),
        new(LlmFilter, "LLM filtro", "Recebe os sinais dos robôs de regras e o modelo local decide se aceita cada um, com justificação.", ArenaBotKind.LlmFilter),
        new(LlmFree, "LLM livre", "Uma vez por dia o modelo local vê os 15 ativos que mais se mexeram e escolhe ele próprio as trades, o stop e o alvo.", ArenaBotKind.LlmFree)
    ];

    public static ArenaBot? Find(string key) => All.FirstOrDefault(b => b.Key == key);
}

public static class ArenaExitReasons
{
    public const string Stop = "Stop";
    public const string Target = "Alvo";
    public const string Time = "Tempo";
    public const string NoPrice = "Sem preço";
}

public static class ArenaVerdicts
{
    public const string Better = "better";
    public const string Worse = "worse";
    public const string NoEdge = "noedge";
    public const string Small = "small";
    public const string Control = "control";
    public const string Reference = "reference";
    public const string LiveOnly = "liveonly";
}

public sealed class ArenaTrade
{
    public long Id { get; set; }
    public string BotKey { get; set; } = string.Empty;
    public string Symbol { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public AssetClass AssetClass { get; set; }
    public TradeDirection Direction { get; set; }
    public DateTimeOffset SignalBarTime { get; set; }
    public DateTimeOffset DecidedAt { get; set; }
    public double StopDistance { get; set; }
    public double? TargetDistance { get; set; }
    public int MaxBars { get; set; }
    public ArenaTradeStatus Status { get; set; }
    public DateTimeOffset? OpenedAt { get; set; }
    public double? EntryPrice { get; set; }
    public double Quantity { get; set; }
    public double RiskAmount { get; set; }
    public double? StopLoss { get; set; }
    public double? TakeProfit { get; set; }
    public int BarsHeld { get; set; }
    public double? LastPrice { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public double? ExitPrice { get; set; }
    public string? ExitReason { get; set; }
    public double? NetPnl { get; set; }
    public double? NetR { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public sealed class ArenaEquity
{
    public long Id { get; set; }
    public string BotKey { get; set; } = string.Empty;
    public DateOnly Day { get; set; }
    public double Equity { get; set; }
}

public sealed record ArenaSignal(TradeDirection Direction, double Score, string Reason, double StopDistance, double? TargetDistance, int MaxBars);

public sealed record ArenaSeries(string Symbol, string Name, AssetClass AssetClass, IReadOnlyList<Candle> Candles);

public sealed record ArenaEquityPoint(DateTimeOffset Time, double Equity);

public sealed record ArenaTradeView(
    string Symbol,
    string Name,
    TradeDirection Direction,
    ArenaTradeStatus Status,
    DateTimeOffset? EntryTime,
    DateTimeOffset? ExitTime,
    double? Entry,
    double? Exit,
    double? StopLoss,
    double? TakeProfit,
    double? LastPrice,
    double? NetPnl,
    double? NetR,
    string? ExitReason,
    string Reason);

public sealed record ArenaBotResult(
    string Key,
    string Name,
    string Description,
    ArenaBotKind Kind,
    double Equity,
    double ReturnPercent,
    double MaxDrawdownPercent,
    PerformanceGroup Stats,
    string Verdict,
    string VerdictText,
    IReadOnlyList<ArenaEquityPoint> Curve,
    IReadOnlyList<ArenaTradeView> Open,
    IReadOnlyList<ArenaTradeView> Recent,
    string? Note = null);

public sealed record ArenaHistoryResult(
    DateTimeOffset GeneratedAt,
    DateTimeOffset From,
    DateTimeOffset To,
    int Symbols,
    IReadOnlyList<ArenaBotResult> Bots,
    IReadOnlyList<string> Notes);

public sealed record ArenaLiveOverview(
    DateTimeOffset? StartedAt,
    DateTimeOffset? LastRunAt,
    string LlmName,
    bool LlmEnabled,
    IReadOnlyList<ArenaBotResult> Bots);

public sealed class ArenaLiveState
{
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? LastRunAt { get; set; }
    public DateOnly? LastRunDay { get; set; }
    public Dictionary<string, DateTimeOffset> LastSignalBar { get; set; } = [];
    public Dictionary<string, string> BotNotes { get; set; } = [];
}

public sealed record ArenaJobStatus(bool LiveRunning, bool HistoryRunning, string? LastError);

public sealed record ArenaView(ArenaLiveOverview Live, ArenaHistoryResult? History, ArenaJobStatus Status);
