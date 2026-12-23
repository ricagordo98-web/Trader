namespace Trader.Core.Bets;

public static class BetLimitRules
{
    public static readonly TimeSpan IncreaseDelay = TimeSpan.FromHours(24);
    public static readonly TimeSpan MaxPause = TimeSpan.FromDays(365);

    public static BetLimitsState Normalize(BetLimitsState state, DateTimeOffset now)
    {
        if (state.PendingEffectiveAt is not { } at || at > now)
        {
            return state;
        }

        return state with
        {
            MonthlyLossLimit = state.PendingLossLimit ?? state.MonthlyLossLimit,
            MonthlyStakeLimit = state.PendingStakeLimit ?? state.MonthlyStakeLimit,
            PendingLossLimit = null,
            PendingStakeLimit = null,
            PendingEffectiveAt = null
        };
    }

    public static (BetLimitsState State, bool Delayed) Apply(BetLimitsState current, BetLimits desired, DateTimeOffset now)
    {
        BetLimitsState state = Normalize(current, now);
        bool delayed = false;
        double? pendingLoss = null;
        double? pendingStake = null;
        double loss = state.MonthlyLossLimit;
        double stake = state.MonthlyStakeLimit;

        if (IsLooser(desired.MonthlyLossLimit, state.MonthlyLossLimit))
        {
            pendingLoss = desired.MonthlyLossLimit;
            delayed = true;
        }
        else
        {
            loss = desired.MonthlyLossLimit;
        }

        if (IsLooser(desired.MonthlyStakeLimit, state.MonthlyStakeLimit))
        {
            pendingStake = desired.MonthlyStakeLimit;
            delayed = true;
        }
        else
        {
            stake = desired.MonthlyStakeLimit;
        }

        DateTimeOffset? effectiveAt = delayed
            ? state.PendingEffectiveAt is { } existing && state.PendingLossLimit == pendingLoss && state.PendingStakeLimit == pendingStake ? existing : now + IncreaseDelay
            : null;

        return (state with
        {
            MonthlyLossLimit = loss,
            MonthlyStakeLimit = stake,
            PendingLossLimit = pendingLoss,
            PendingStakeLimit = pendingStake,
            PendingEffectiveAt = effectiveAt
        }, delayed);
    }

    public static string? ExtendPause(BetLimitsState state, DateTimeOffset until, DateTimeOffset now, out BetLimitsState result)
    {
        result = state;

        if (until <= now)
        {
            return "A pausa tem de terminar no futuro.";
        }

        if (until - now > MaxPause)
        {
            return "A pausa pode durar no máximo 1 ano. Para mais tempo usa a autoexclusão do SRIJ.";
        }

        if (state.PausedUntil is { } existing && existing > now && until <= existing)
        {
            return "Já estás em pausa até mais tarde: a pausa só se pode prolongar, nunca encurtar.";
        }

        result = state with { PausedUntil = until };
        return null;
    }

    private static bool IsLooser(double desired, double current) => Rank(desired) > Rank(current);

    private static double Rank(double limit) => limit <= 0 ? double.PositiveInfinity : limit;
}

public sealed record OddsLine(double Odds, double Implied, double FairProbability, double FairOdds);

public sealed record OddsMarket(IReadOnlyList<OddsLine> Lines, double Overround);

public static class OddsMath
{
    public static OddsMarket? Market(IReadOnlyList<double> odds)
    {
        if (odds.Count < 2 || odds.Any(o => !double.IsFinite(o) || o <= 1))
        {
            return null;
        }

        double sum = odds.Sum(o => 1 / o);

        return new OddsMarket(
            odds.Select(o => new OddsLine(o, 1 / o, 1 / o / sum, sum * o)).ToList(),
            sum - 1);
    }
}

public sealed record StakeAdvice(double Ev, double? FullKelly, double Stake, string Reading);

public static class StakeAdvisor
{
    public const double KellyFraction = 0.25;
    public const double MaxBankrollShare = 0.02;

    public static StakeAdvice Suggest(double bankroll, double odds, double probability, double? remainingStakeLimit, double? remainingLossBudget)
    {
        if (!double.IsFinite(bankroll) || bankroll <= 0 || !double.IsFinite(odds) || odds <= 1 || !double.IsFinite(probability) || probability <= 0 || probability >= 1)
        {
            return new StakeAdvice(0, null, 0, "Indica a banca, as odds (maiores que 1) e a tua probabilidade (entre 0 e 100%).");
        }

        double ev = probability * odds - 1;

        if (ev <= 0)
        {
            return new StakeAdvice(ev, null, 0, "Valor esperado negativo ou nulo com a tua probabilidade: não apostes.");
        }

        double kelly = ev / (odds - 1);
        double stake = bankroll * Math.Min(kelly * KellyFraction, MaxBankrollShare);
        string reading = $"Um quarto de Kelly, com teto de {MaxBankrollShare:P0} da banca. A tua probabilidade é a parte frágil: se estiver 5 pontos acima da realidade, o valor esperado desaparece.";

        if (remainingStakeLimit is { } stakeRoom && stakeRoom < stake)
        {
            stake = Math.Max(0, stakeRoom);
            reading = "Limitado pelo que ainda podes apostar este mês. " + reading;
        }

        if (remainingLossBudget is { } lossRoom && lossRoom < stake)
        {
            stake = Math.Max(0, lossRoom);
            reading = "Limitado pelo que ainda podes perder este mês. " + reading;
        }

        stake = Math.Floor(stake * 100) / 100;
        return new StakeAdvice(ev, kelly, stake, stake <= 0 ? "Sem margem nos teus limites deste mês." : reading);
    }
}

public static class BetStatistics
{
    private const double Z95 = 1.96;
    private const double TargetPrecision = 0.05;

    public static BetTrackRecord Track(IReadOnlyList<Bet> bets)
    {
        List<Bet> settled = bets.Where(b => b.Status is BetStatus.Won or BetStatus.Lost && b.Stake > 0).ToList();
        double[] returns = settled.Select(b => BetCalculator.Net(b)!.Value / b.Stake).ToArray();
        List<Bet> withClosing = bets.Where(b => b.Odds is > 1 && b.ClosingOdds is > 1).ToList();
        double[] clv = withClosing.Select(b => b.Odds!.Value / b.ClosingOdds!.Value - 1).ToArray();

        double? roi = null;
        double? low = null;
        double? high = null;
        int? needed = null;

        if (returns.Length > 0)
        {
            roi = returns.Average();
        }

        if (returns.Length >= 2)
        {
            double mean = returns.Average();
            double sd = Math.Sqrt(returns.Sum(r => (r - mean) * (r - mean)) / (returns.Length - 1));
            double se = sd / Math.Sqrt(returns.Length);
            low = mean - Z95 * se;
            high = mean + Z95 * se;

            if (sd > 0)
            {
                needed = (int)Math.Ceiling(Math.Pow(Z95 * sd / TargetPrecision, 2));
            }
        }

        List<double> oddsList = settled.Where(b => b.Odds is > 1).Select(b => b.Odds!.Value).ToList();
        double? averageOdds = oddsList.Count > 0 ? oddsList.Average() : null;

        return new BetTrackRecord(
            settled.Count,
            roi,
            low,
            high,
            averageOdds,
            needed,
            clv.Length,
            clv.Length > 0 ? clv.Average() : null,
            clv.Length > 0 ? clv.Count(c => c > 0) / (double)clv.Length : null,
            Reading(settled.Count, low, high, needed));
    }

    private static string Reading(int settled, double? low, double? high, int? needed)
    {
        if (settled < 30 || low is null || high is null)
        {
            return $"Só {settled} apostas resolvidas: o resultado é sobretudo sorte. São precisas centenas para medir o retorno.";
        }

        string need = needed is { } n ? $" Para medir o retorno com ±5 pontos são precisas cerca de {n:N0} apostas como as tuas." : string.Empty;

        if (high < 0)
        {
            return "Perdes de forma consistente: o intervalo está todo abaixo de zero." + need;
        }

        if (low > 0)
        {
            return "Resultado positivo e o intervalo está acima de zero. Confirma com as odds de fecho (CLV) antes de acreditar." + need;
        }

        return "O intervalo inclui zero: ainda não dá para dizer se ganhas ou perdes a longo prazo." + need;
    }
}
