using System.Globalization;
using System.Text;
using System.Text.Json;
using Trader.Core.Models;

namespace Trader.Core.Arena;

public sealed record ArenaAssetSnapshot(
    string Symbol,
    string Name,
    AssetClass AssetClass,
    double Close,
    double? Change5d,
    double? Change1m,
    double? Change3m,
    double? Change12m,
    double Rsi,
    double Atr,
    double AtrPercent,
    bool AboveEma50,
    bool AboveEma200,
    IReadOnlyList<string> Headlines)
{
    public double MoveInAtr => Change5d is { } change && AtrPercent > 0 ? Math.Abs(change * 100) / AtrPercent : 0;

    public static ArenaAssetSnapshot? From(string symbol, string name, AssetClass assetClass, IReadOnlyList<Candle> candles, ArenaIndicators indicators, IReadOnlyList<string> headlines)
    {
        int i = candles.Count - 1;

        if (i < 200 || candles[i].Close <= 0 || indicators.Atr[i] <= 0)
        {
            return null;
        }

        double close = candles[i].Close;
        double? Change(int bars) => i - bars >= 0 && candles[i - bars].Close > 0 ? close / candles[i - bars].Close - 1 : null;

        return new ArenaAssetSnapshot(
            symbol,
            name,
            assetClass,
            close,
            Change(5),
            Change(21),
            Change(63),
            Change(252),
            indicators.Rsi[i],
            indicators.Atr[i],
            indicators.Atr[i] / close * 100,
            close > indicators.Ema50[i],
            close > indicators.Ema200[i],
            headlines);
    }
}

public sealed record ArenaFilterDecision(bool Accept, string Reason);

public sealed record ArenaLlmTrade(string Symbol, TradeDirection Direction, double StopAtr, double TargetAtr, string Reason);

public static class ArenaLlm
{
    public const int MaxFilterCalls = 5;
    public const int FreeShortlist = 10;
    public const double MinStopAtr = 1;
    public const double MaxStopAtr = 4;
    public const double MinTargetAtr = 1;
    public const double MaxTargetAtr = 8;
    private const int MaxReasonLength = 400;
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-PT");

    public const string FilterSystem =
        "És um trader profissional, disciplinado e cético, a gerir uma conta de CFDs. Recebes um sinal técnico para um ativo " +
        "e os dados recentes desse ativo. Decide se aceitas a trade. A trade terá stop a 2 ATR, alvo a 3 ATR e dura no máximo 10 dias, " +
        "com custos de spread e financiamento. Só aceitas quando o contexto (tendência, momentum, notícias) apoia claramente o sinal; na dúvida recusas. " +
        "Responde apenas com JSON: {\"decisao\":\"aceitar\" ou \"recusar\",\"motivo\":\"uma frase curta em português de Portugal\"}.";

    public const string FreeSystem =
        "És um trader profissional e disciplinado a gerir uma conta de CFDs com dinheiro virtual. Recebes uma tabela com ativos e os dados recentes de cada um. " +
        "Podes abrir no máximo o número de trades indicado, ou nenhuma se nada for claro. Cada trade dura no máximo 10 dias e paga spread e financiamento, " +
        "por isso só vale a pena com uma razão concreta. Para cada trade escolhes a direção, o stop e o alvo em múltiplos de ATR " +
        "(stop entre 1 e 4, alvo entre 1 e 8). Responde apenas com JSON: " +
        "{\"trades\":[{\"simbolo\":\"...\",\"direcao\":\"compra\" ou \"venda\",\"stop_atr\":2,\"alvo_atr\":3,\"motivo\":\"uma frase curta em português de Portugal\"}]}.";

    public static string FilterPrompt(ArenaAssetSnapshot asset, TradeDirection direction, string signal) =>
        $"Sinal: {(direction == TradeDirection.Buy ? "COMPRA" : "VENDA")} ({signal})\nAtivo: {Describe(asset)}";

    public static string FreePrompt(IReadOnlyList<ArenaAssetSnapshot> assets, int maxTrades)
    {
        StringBuilder text = new($"Máximo de trades a abrir hoje: {maxTrades}.\nAtivos:\n");

        foreach (ArenaAssetSnapshot asset in assets)
        {
            text.Append("- ").AppendLine(Describe(asset));
        }

        return text.ToString();
    }

    public static string Describe(ArenaAssetSnapshot asset)
    {
        StringBuilder text = new();
        text.Append($"{asset.Symbol} ({asset.Name}, {asset.AssetClass}): fecho {asset.Close.ToString("0.####", Pt)}");
        text.Append($"; 5 dias {Percent(asset.Change5d)}; 1 mês {Percent(asset.Change1m)}; 3 meses {Percent(asset.Change3m)}; 12 meses {Percent(asset.Change12m)}");
        text.Append($"; RSI {asset.Rsi.ToString("0", Pt)}; ATR {asset.AtrPercent.ToString("0.0", Pt)}% do preço");
        text.Append($"; {(asset.AboveEma50 ? "acima" : "abaixo")} da média de 50 dias e {(asset.AboveEma200 ? "acima" : "abaixo")} da de 200");

        if (asset.Headlines.Count > 0)
        {
            text.Append("; notícias: ").Append(string.Join(" | ", asset.Headlines));
        }

        return text.ToString();
    }

    public static ArenaFilterDecision? ParseFilter(string? json)
    {
        if (Parse(json) is not { } root)
        {
            return null;
        }

        string decision = Text(root, "decisao") ?? Text(root, "decision") ?? string.Empty;
        bool? accept = decision.Trim().ToLowerInvariant() switch
        {
            "aceitar" or "aceito" or "aceita" or "accept" or "sim" => true,
            "recusar" or "recuso" or "recusa" or "reject" or "não" or "nao" => false,
            _ => null
        };

        return accept is { } value ? new ArenaFilterDecision(value, Reason(root)) : null;
    }

    public static IReadOnlyList<ArenaLlmTrade> ParseFree(string? json, IReadOnlyCollection<string> symbols, int maxTrades)
    {
        if (Parse(json) is not { } root || !root.TryGetProperty("trades", out JsonElement trades) || trades.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        List<ArenaLlmTrade> result = [];

        foreach (JsonElement item in trades.EnumerateArray())
        {
            if (result.Count >= maxTrades || item.ValueKind != JsonValueKind.Object)
            {
                break;
            }

            string? symbol = Text(item, "simbolo") ?? Text(item, "symbol");
            string direction = (Text(item, "direcao") ?? Text(item, "direction") ?? string.Empty).Trim().ToLowerInvariant();
            string? match = symbols.FirstOrDefault(s => string.Equals(s, symbol?.Trim(), StringComparison.OrdinalIgnoreCase));
            TradeDirection? side = direction switch
            {
                "compra" or "comprar" or "buy" or "long" => TradeDirection.Buy,
                "venda" or "vender" or "sell" or "short" => TradeDirection.Sell,
                _ => null
            };

            if (match is null || side is null || result.Any(t => t.Symbol == match))
            {
                continue;
            }

            double stop = Math.Clamp(Number(item, "stop_atr") ?? ArenaRules.DefaultStopAtr, MinStopAtr, MaxStopAtr);
            double target = Math.Clamp(Number(item, "alvo_atr") ?? ArenaRules.DefaultTargetAtr, MinTargetAtr, MaxTargetAtr);
            result.Add(new ArenaLlmTrade(match, side.Value, stop, target, Reason(item)));
        }

        return result;
    }

    private static JsonElement? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        int start = json.IndexOf('{');
        int end = json.LastIndexOf('}');

        if (start < 0 || end <= start)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json[start..(end + 1)]);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static double? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number) && double.IsFinite(number)
            ? number
            : null;

    private static string Reason(JsonElement element)
    {
        string reason = (Text(element, "motivo") ?? Text(element, "reason") ?? "Sem justificação.").Trim();
        return reason.Length > MaxReasonLength ? reason[..MaxReasonLength] + "…" : reason;
    }

    private static string Percent(double? value) => value is { } v ? (v * 100).ToString("+0.0;-0.0", Pt) + "%" : "n/d";
}
