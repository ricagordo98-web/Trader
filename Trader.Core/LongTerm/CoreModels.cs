using Trader.Core.Journal;

namespace Trader.Core.LongTerm;

public sealed record CoreTarget(string Symbol, double Percent);

public sealed record CorePlan(double MonthlyContribution, IReadOnlyList<CoreTarget> Targets);

public sealed record CoreHolding(string Symbol, string Name, double Quantity, double Cost, double LastFxRate);

public sealed record CoreBuyLine(string Symbol, double Amount, double? Quantity, double? Price);

public static class CorePlanValidator
{
    public const int MaxTargets = 10;

    public static IReadOnlyList<string> Validate(CorePlan plan)
    {
        List<string> errors = [];

        if (!double.IsFinite(plan.MonthlyContribution) || plan.MonthlyContribution is < 0 or > 1_000_000)
        {
            errors.Add("A contribuição mensal tem de ser zero ou positiva.");
        }

        if (plan.Targets.Count > MaxTargets)
        {
            errors.Add($"No máximo {MaxTargets} ativos no plano.");
        }

        if (plan.Targets.Any(t => string.IsNullOrWhiteSpace(t.Symbol) || t.Symbol.Trim().Length > 32 || !double.IsFinite(t.Percent) || t.Percent is <= 0 or > 100))
        {
            errors.Add("Cada ativo precisa de símbolo e de uma percentagem entre 0 e 100.");
        }

        if (plan.Targets.Select(t => t.Symbol.Trim().ToUpperInvariant()).Distinct().Count() != plan.Targets.Count)
        {
            errors.Add("Há ativos repetidos no plano.");
        }

        if (plan.Targets.Count > 0 && Math.Abs(plan.Targets.Sum(t => t.Percent) - 100) > 0.01)
        {
            errors.Add("As percentagens têm de somar 100%.");
        }

        return errors;
    }
}

public static class CoreMath
{
    public static IReadOnlyList<CoreHolding> Holdings(IEnumerable<JournalTradeDto> openLongTermTrades) => openLongTermTrades
        .Where(t => t.Status == TradeStatus.Open && t.Direction == Models.TradeDirection.Buy)
        .GroupBy(t => t.Symbol)
        .Select(g =>
        {
            JournalTradeDto latest = g.OrderBy(t => t.EntryTime).Last();
            return new CoreHolding(
                g.Key,
                latest.Name,
                g.Sum(t => t.Quantity),
                g.Sum(t => t.EntryPrice * t.Quantity * t.FxRate + t.Fees),
                latest.FxRate);
        })
        .OrderBy(h => h.Symbol)
        .ToList();

    public static double? Value(CoreHolding holding, double? price) => price is { } p && p > 0 ? holding.Quantity * p * holding.LastFxRate : null;

    public static IReadOnlyList<CoreBuyLine> Suggest(CorePlan plan, IReadOnlyDictionary<string, double> currentValues, IReadOnlyDictionary<string, double?> pricesInAccountCurrency, double contribution)
    {
        if (plan.Targets.Count == 0 || contribution <= 0)
        {
            return plan.Targets.Select(t => new CoreBuyLine(t.Symbol, 0, null, null)).ToList();
        }

        double current = plan.Targets.Sum(t => currentValues.GetValueOrDefault(t.Symbol));
        double total = current + contribution;
        double[] wanted = plan.Targets.Select(t => Math.Max(0, t.Percent / 100 * total - currentValues.GetValueOrDefault(t.Symbol))).ToArray();
        double sum = wanted.Sum();

        return plan.Targets.Select((t, i) =>
        {
            double amount = sum > 0 ? Math.Round(wanted[i] * contribution / sum, 2) : 0;
            double? price = pricesInAccountCurrency.GetValueOrDefault(t.Symbol);
            double? quantity = price is > 0 && amount > 0 ? Math.Round(amount / price.Value, 4) : null;
            return new CoreBuyLine(t.Symbol, amount, quantity, price);
        }).ToList();
    }
}
