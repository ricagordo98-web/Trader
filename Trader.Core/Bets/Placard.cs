using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Trader.Core.Bets;

public sealed class PlacardUnavailableException(string message) : Exception(message);

public static partial class PlacardParser
{
    public const string SourceName = "Placard";

    private static readonly Dictionary<string, int> Months = new()
    {
        ["jan"] = 1, ["fev"] = 2, ["mar"] = 3, ["abr"] = 4, ["mai"] = 5, ["jun"] = 6,
        ["jul"] = 7, ["ago"] = 8, ["set"] = 9, ["out"] = 10, ["nov"] = 11, ["dez"] = 12
    };

    public static TimeZoneInfo LisbonZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");
        }
    }

    public static ParsedOdds Parse(string html, DateTimeOffset now, TimeZoneInfo zone)
    {
        List<string> tokens = Flatten(html);
        List<OddsEvent> events = [];
        string competition = string.Empty;

        for (int i = 0; i < tokens.Count; i++)
        {
            if (i >= 2 && i + 2 < tokens.Count && tokens[i] == "1" && tokens[i + 1] == "X" && tokens[i + 2] == "2")
            {
                competition = tokens[i - 2];
                continue;
            }

            if (TryReadRow(tokens, i, competition, now, zone) is { } found)
            {
                events.Add(found);
            }
        }

        return events.Count == 0
            ? new ParsedOdds([], "Não encontrei jogos de futebol com o resultado final (1X2) na página do Placard. Pode ter mudado o formato, ou não há jogos agora.")
            : new ParsedOdds(events.DistinctBy(e => e.EventId).OrderBy(e => e.Start).ToList(), null);
    }

    private static OddsEvent? TryReadRow(List<string> tokens, int index, string competition, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (index + 5 >= tokens.Count || ReadStart(tokens[index], now, zone) is not { } start || start <= now)
        {
            return null;
        }

        string home = tokens[index + 1];
        string away = tokens[index + 2];

        if (IsOdd(home) || IsOdd(away) || ReadStart(home, now, zone) is not null || ReadStart(away, now, zone) is not null)
        {
            return null;
        }

        string[] raw = [tokens[index + 3], tokens[index + 4], tokens[index + 5]];

        if (raw.Any(r => !IsOdd(r)) || index + 6 < tokens.Count && IsOdd(tokens[index + 6]))
        {
            return null;
        }

        double[] odds = raw.Select(r => double.Parse(r, CultureInfo.InvariantCulture)).ToArray();

        if (OddsMath.Market(odds) is null)
        {
            return null;
        }

        return new OddsEvent(SourceName, $"{start:yyyyMMddHHmm}|{home}|{away}", competition, home, away, start, odds[0], odds[1], odds[2]);
    }

    private static DateTimeOffset? ReadStart(string token, DateTimeOffset now, TimeZoneInfo zone)
    {
        Match match = StartPattern().Match(token);

        if (!match.Success)
        {
            return null;
        }

        DateTime today = TimeZoneInfo.ConvertTime(now, zone).Date;
        int hour = int.Parse(match.Groups["h"].Value, CultureInfo.InvariantCulture);
        int minute = int.Parse(match.Groups["min"].Value, CultureInfo.InvariantCulture);

        if (hour > 23 || minute > 59)
        {
            return null;
        }

        DateTime date;

        if (match.Groups["rel"].Success)
        {
            date = match.Groups["rel"].Value == "Hoje" ? today : today.AddDays(1);
        }
        else if (Months.TryGetValue(match.Groups["m"].Value, out int month))
        {
            int day = int.Parse(match.Groups["d"].Value, CultureInfo.InvariantCulture);

            if (day < 1 || day > DateTime.DaysInMonth(today.Year, month))
            {
                return null;
            }

            date = new DateTime(today.Year, month, day);

            if (date < today.AddDays(-30))
            {
                date = date.AddYears(1);
            }
        }
        else
        {
            return null;
        }

        DateTime local = DateTime.SpecifyKind(date.AddHours(hour).AddMinutes(minute), DateTimeKind.Unspecified);

        return zone.IsInvalidTime(local) ? null : new DateTimeOffset(local, zone.GetUtcOffset(local));
    }

    private static bool IsOdd(string token) => OddPattern().IsMatch(token);

    private static List<string> Flatten(string html)
    {
        string stripped = BlockPattern().Replace(html, string.Empty);
        string text = TagPattern().Replace(stripped, "|");

        return WebUtility.HtmlDecode(text).Split('|').Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
    }

    [GeneratedRegex(@"^(?:(?<rel>Hoje|Amanhã)|(?<d>\d{1,2}) de (?<m>[a-zç]{3,4})\.?),\s*(?<h>\d{1,2}):(?<min>\d{2})$")]
    private static partial Regex StartPattern();

    [GeneratedRegex(@"^\d{1,3}\.\d{2}$")]
    private static partial Regex OddPattern();

    [GeneratedRegex(@"<(script|style|svg)[\s\S]*?</\1>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockPattern();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagPattern();
}

public sealed record OddsAttachment(IReadOnlyList<OddsMatchDto> Matches, IReadOnlyList<OddsMatchDto> Unpaired);

public static class OddsMatcher
{
    public static readonly TimeSpan KickoffTolerance = TimeSpan.FromMinutes(10);

    private static readonly HashSet<string> Filler =
    [
        "fc", "cf", "sc", "sl", "cd", "ac", "as", "afc", "ud", "cp", "sad", "fk", "sk", "ssc", "de", "da", "do", "di", "del", "the", "club", "clube", "futebol"
    ];

    public static OddsAttachment Attach(IReadOnlyList<OddsMatchDto> matches, IReadOnlyList<OddsEvent> others)
    {
        HashSet<string> used = [];
        List<OddsMatchDto> result = [];

        foreach (OddsMatchDto match in matches)
        {
            List<OddsEvent> candidates = others
                .Where(o => (o.Start - match.Start).Duration() <= KickoffTolerance && SameTeam(match.Home, o.Home) && SameTeam(match.Away, o.Away))
                .ToList();

            if (candidates.Count == 1 && ToQuote(match, candidates[0]) is { } quote)
            {
                used.Add(candidates[0].EventId);
                result.Add(match with { Placard = quote });
                continue;
            }

            result.Add(match);
        }

        return new OddsAttachment(result, others.Where(o => !used.Contains(o.EventId)).Select(OddsCatalog.ToMatch).ToList());
    }

    public static bool SameTeam(string left, string right)
    {
        HashSet<string> a = Tokens(left);
        HashSet<string> b = Tokens(right);

        return a.Count > 0 && b.Count > 0 && (a.IsSubsetOf(b) || b.IsSubsetOf(a));
    }

    private static OddsQuote? ToQuote(OddsMatchDto reference, OddsEvent other)
    {
        double[] mine = [reference.HomeOdds, reference.DrawOdds, reference.AwayOdds];
        double[] theirs = [other.HomeOdds, other.DrawOdds, other.AwayOdds];

        if (mine.Select((m, i) => 1 / Math.Max(m, theirs[i])).Sum() < 1)
        {
            return null;
        }

        bool big = mine.Select((m, i) => Math.Abs(theirs[i] / m - 1)).Any(d => d > OddsComparer.SuspiciousDifference);

        return new OddsQuote(other.Source, other.HomeOdds, other.DrawOdds, other.AwayOdds, OddsMath.Market(theirs)!.Overround, big);
    }

    private static HashSet<string> Tokens(string name)
    {
        string decomposed = name.Normalize(NormalizationForm.FormD);
        StringBuilder builder = new();

        foreach (char c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
            }
        }

        return builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => !Filler.Contains(t)).ToHashSet();
    }
}
