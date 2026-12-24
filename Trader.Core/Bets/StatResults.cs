namespace Trader.Core.Bets;

public sealed record StatLineResult(StatSide Side, double Line, double Probability, bool Happened)
{
    public bool Right => Probability >= 0.5 == Happened;

    public double Confidence => Math.Max(Probability, 1 - Probability);
}

public sealed record StatMarketResult(StatKind Kind, int Home, int Away, IReadOnlyList<StatLineResult> Lines);

public sealed record StatFinishedMatch(long Id, string League, string Home, string Away, DateTimeOffset Start, int? HomeGoals, int? AwayGoals, int Right, int Lines, double ExpectedRight);

public sealed record StatCalibrationBand(double From, double To, int Lines, double Predicted, double Actual);

public static class StatResults
{
    public static StatMarketResult? For(StatKind kind, IReadOnlyList<double> probabilities, StatMatch match)
    {
        if (match.Value(kind) is not { } value)
        {
            return null;
        }

        StatSettings settings = StatSettings.For(kind);
        bool[] hits = StatScore.Hits(kind, value);
        List<(StatSide Side, double Line)> lines =
        [
            .. settings.MatchLines.Select(l => (StatSide.Match, l)),
            .. settings.TeamLines.Select(l => (StatSide.Home, l)),
            .. settings.TeamLines.Select(l => (StatSide.Away, l))
        ];

        return new StatMarketResult(kind, value.Home, value.Away, lines.Select((l, i) => new StatLineResult(l.Side, l.Line, probabilities[i], hits[i])).ToList());
    }
}

// Lines are counted on the side the model preferred, so every band goes from 50% up.
public sealed class StatCalibration
{
    private const int Bands = 5;
    private const double Width = 0.1;
    private readonly int[] _lines = new int[Bands];
    private readonly double[] _predicted = new double[Bands];
    private readonly int[] _happened = new int[Bands];

    public void Add(double probability, bool happened)
    {
        double confidence = Math.Max(probability, 1 - probability);
        int band = Math.Clamp((int)((confidence - 0.5) / Width), 0, Bands - 1);
        _lines[band]++;
        _predicted[band] += confidence;
        _happened[band] += probability >= 0.5 == happened ? 1 : 0;
    }

    public void Add(StatCalibration other)
    {
        for (int i = 0; i < Bands; i++)
        {
            _lines[i] += other._lines[i];
            _predicted[i] += other._predicted[i];
            _happened[i] += other._happened[i];
        }
    }

    public IReadOnlyList<StatCalibrationBand> ToBands() => Enumerable.Range(0, Bands)
        .Where(i => _lines[i] > 0)
        .Select(i => new StatCalibrationBand(0.5 + i * Width, 0.5 + (i + 1) * Width, _lines[i], _predicted[i] / _lines[i], _happened[i] / (double)_lines[i]))
        .ToList();
}
