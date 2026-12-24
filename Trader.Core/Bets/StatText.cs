using System.Globalization;

namespace Trader.Core.Bets;

public enum StatVerdict
{
    Unproven,
    Bad,
    Thin,
    Value,
    Suspicious
}

public static class StatText
{
    public const double MinEdge = 0.05;
    public const double SuspiciousEdge = 0.25;
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-PT");

    public static string Name(StatKind kind) => kind switch
    {
        StatKind.Goals => "Golos",
        StatKind.Shots => "Remates",
        StatKind.OnTarget => "Remates à baliza",
        StatKind.Corners => "Cantos",
        StatKind.Offsides => "Foras de jogo",
        StatKind.Fouls => "Faltas",
        _ => "Cartões"
    };

    public static string Pick(StatKind kind, StatSide side, double line, bool over, string home, string away)
    {
        string pick = $"{(over ? "Mais" : "Menos")} de {line.ToString("0.0", Pt)} {Name(kind).ToLower(Pt)}";
        return side switch { StatSide.Home => $"{home}: {pick.ToLower(Pt)}", StatSide.Away => $"{away}: {pick.ToLower(Pt)}", _ => pick };
    }

    public static StatVerdict Verdict(double probability, double price, bool proven) => (probability * price - 1) switch
    {
        < 0 => StatVerdict.Bad,
        _ when !proven => StatVerdict.Unproven,
        >= SuspiciousEdge => StatVerdict.Suspicious,
        >= MinEdge => StatVerdict.Value,
        _ => StatVerdict.Thin
    };

    public static string Describe(StatVerdict verdict, double probability) => verdict switch
    {
        StatVerdict.Bad => $"Não compensa. Só a partir de uma odd de {(1 / probability).ToString("0.00", Pt)}.",
        StatVerdict.Unproven => "A conta dá positivo, mas o modelo não passou no teste neste mercado. Não te fies.",
        StatVerdict.Suspicious => "Diferença grande demais. Confirma a linha, a equipa e se a odd ainda existe: o mais provável é haver um engano ou uma notícia que o modelo não conhece.",
        StatVerdict.Value => "Tem valor, segundo o modelo. Guarda em papel para ver se ele tem razão.",
        _ => "Quase justa: a vantagem é pequena demais para o erro do modelo."
    };
}
