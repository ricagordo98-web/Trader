namespace Trader.Core.Bets;

public sealed record SimulationInput(double Bankroll, double StakePercent, double Odds, double WinProbability, int Bets, int Runs = 2000, int Seed = 7);

public sealed record SimulationResult(
    double MedianFinal,
    double P10Final,
    double P90Final,
    double ChanceOfLoss,
    double ChanceOfRuin,
    double MedianMaxDrawdown,
    double P95MaxDrawdown,
    IReadOnlyList<int> Steps,
    IReadOnlyList<double> P10Path,
    IReadOnlyList<double> MedianPath,
    IReadOnlyList<double> P90Path);

public static class BankrollSimulator
{
    public const int MaxBets = 5000;
    public const int MaxRuns = 5000;
    public const double RuinFraction = 0.1;
    private const int PathPoints = 40;

    public static string? Validate(SimulationInput input)
    {
        if (!double.IsFinite(input.Bankroll) || input.Bankroll <= 0)
        {
            return "Indica a banca inicial.";
        }

        if (!double.IsFinite(input.StakePercent) || input.StakePercent <= 0 || input.StakePercent > 100)
        {
            return "O valor por aposta tem de estar entre 0 e 100% da banca.";
        }

        if (!double.IsFinite(input.Odds) || input.Odds <= 1)
        {
            return "As odds têm de ser maiores que 1.";
        }

        if (!double.IsFinite(input.WinProbability) || input.WinProbability <= 0 || input.WinProbability >= 1)
        {
            return "A probabilidade de ganhar tem de estar entre 0 e 100%.";
        }

        return input.Bets is < 1 or > MaxBets || input.Runs is < 100 or > MaxRuns ? "Número de apostas ou de simulações fora dos limites." : null;
    }

    public static SimulationResult Run(SimulationInput input)
    {
        Random random = new(input.Seed);
        int[] steps = Enumerable.Range(0, PathPoints + 1).Select(i => (int)Math.Round(i * (double)input.Bets / PathPoints)).Distinct().ToArray();
        double[][] atStep = steps.Select(_ => new double[input.Runs]).ToArray();
        double[] finals = new double[input.Runs];
        double[] drawdowns = new double[input.Runs];
        int ruined = 0;

        for (int run = 0; run < input.Runs; run++)
        {
            double bankroll = input.Bankroll;
            double peak = bankroll;
            double maxDrawdown = 0;
            bool ruin = false;
            int stepIndex = 0;

            if (steps[0] == 0)
            {
                atStep[0][run] = bankroll;
                stepIndex = 1;
            }

            for (int bet = 1; bet <= input.Bets; bet++)
            {
                double stake = bankroll * input.StakePercent / 100;
                bankroll += random.NextDouble() < input.WinProbability ? stake * (input.Odds - 1) : -stake;
                peak = Math.Max(peak, bankroll);
                maxDrawdown = Math.Max(maxDrawdown, 1 - bankroll / peak);

                if (bankroll <= input.Bankroll * RuinFraction)
                {
                    ruin = true;
                }

                if (stepIndex < steps.Length && bet == steps[stepIndex])
                {
                    atStep[stepIndex][run] = bankroll;
                    stepIndex++;
                }
            }

            finals[run] = bankroll;
            drawdowns[run] = maxDrawdown;
            ruined += ruin ? 1 : 0;
        }

        double[] sortedFinals = finals.Order().ToArray();
        double[] sortedDrawdowns = drawdowns.Order().ToArray();

        return new SimulationResult(
            Percentile(sortedFinals, 0.5),
            Percentile(sortedFinals, 0.1),
            Percentile(sortedFinals, 0.9),
            finals.Count(f => f < input.Bankroll) / (double)input.Runs,
            ruined / (double)input.Runs,
            Percentile(sortedDrawdowns, 0.5),
            Percentile(sortedDrawdowns, 0.95),
            steps,
            atStep.Select(a => Percentile(a.Order().ToArray(), 0.1)).ToList(),
            atStep.Select(a => Percentile(a.Order().ToArray(), 0.5)).ToList(),
            atStep.Select(a => Percentile(a.Order().ToArray(), 0.9)).ToList());
    }

    private static double Percentile(double[] sorted, double p) => sorted[Math.Clamp((int)Math.Round(p * (sorted.Length - 1)), 0, sorted.Length - 1)];
}

public sealed record BreakdownRow(string Group, int Count, double Staked, double Net, double? Roi, bool SmallSample);

public sealed record BetBreakdown(IReadOnlyList<BreakdownRow> ByPlatform, IReadOnlyList<BreakdownRow> ByKind, IReadOnlyList<BreakdownRow> ByOdds);

public static class BetBreakdownCalculator
{
    public const int MinSample = 20;

    public static BetBreakdown Calculate(IReadOnlyList<Bet> bets)
    {
        List<Bet> settled = bets.Where(b => b.Status is BetStatus.Won or BetStatus.Lost && b.Stake > 0).ToList();

        return new BetBreakdown(
            Rows(settled, b => string.IsNullOrWhiteSpace(b.Platform) ? "Sem operador" : b.Platform.Trim()),
            Rows(settled, b => b.Kind switch { BetKind.Sports => "Desporto", BetKind.EuroMillions => "Euromilhões", BetKind.EuroDreams => "EuroDreams", BetKind.Totoloto => "Totoloto", _ => "Outra" }),
            Rows(settled, b => OddsBand(b.Odds)));
    }

    public static string OddsBand(double? odds) => odds switch
    {
        null => "Sem odds",
        < 1.5 => "Até 1,50",
        < 2 => "1,50 a 1,99",
        < 3 => "2,00 a 2,99",
        _ => "3,00 ou mais"
    };

    private static List<BreakdownRow> Rows(List<Bet> settled, Func<Bet, string> key) => settled
        .GroupBy(key)
        .Select(g =>
        {
            double staked = g.Sum(b => b.Stake);
            double net = g.Sum(b => BetCalculator.Net(b)!.Value);
            return new BreakdownRow(g.Key, g.Count(), staked, net, staked > 0 ? net / staked : null, g.Count() < MinSample);
        })
        .OrderBy(r => r.SmallSample)
        .ThenBy(r => r.Net)
        .ToList();
}

public static class BetReminders
{
    public static readonly TimeSpan After = TimeSpan.FromHours(48);
    public const string Symbol = "APOSTAS";

    public static string TitleFor(Bet bet) => $"Aposta por resolver #{bet.Id}";

    public static IReadOnlyList<Alerts.Alert> Due(string userId, IEnumerable<Bet> bets, ISet<string> alreadySent, DateTimeOffset now) => bets
        .Where(b => b.Status == BetStatus.Pending && now - b.PlacedAt >= After && !alreadySent.Contains(TitleFor(b)))
        .Select(b =>
        {
            string text = b.Description.Length > 60 ? b.Description[..60] + "…" : b.Description;
            int days = (int)(now - b.PlacedAt).TotalDays;

            return new Alerts.Alert
            {
                UserId = userId,
                Kind = Alerts.AlertKind.BetReminder,
                Symbol = Symbol,
                Title = TitleFor(b),
                Message = $"«{text}» está por resolver há {days} dias. Resolve-a para o registo e os limites ficarem certos.",
                CreatedAt = now
            };
        })
        .ToList();
}
