using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Trader.Core.Bets;

public sealed record OddsEvent(string Source, string EventId, string Competition, string Home, string Away, DateTimeOffset Start, double HomeOdds, double DrawOdds, double AwayOdds);

public sealed record OddsMatchDto(
    string Id,
    string Source,
    string Competition,
    string Home,
    string Away,
    DateTimeOffset Start,
    double HomeOdds,
    double DrawOdds,
    double AwayOdds,
    double Margin,
    double FairHome,
    double FairDraw,
    double FairAway,
    OddsQuote? Placard = null);

public sealed record OddsQuote(string Source, double HomeOdds, double DrawOdds, double AwayOdds, double Margin, bool Suspicious);

public sealed record OddsSnapshot(
    DateTimeOffset FetchedAt,
    string Source,
    IReadOnlyList<OddsMatchDto> Matches,
    string? Failure,
    bool FromCache,
    string? PlacardNote = null,
    DateTimeOffset? PlacardAt = null,
    IReadOnlyList<OddsMatchDto>? PlacardOnly = null);

public sealed record OddsLeg(string Outcome, double Reference, double Other, double DifferencePercent, bool OtherIsBetter);

public sealed record OddsComparison(IReadOnlyList<OddsLeg> Legs, double ReferenceMargin, double OtherMargin, bool Suspicious, string? Warning);

public sealed record ParsedOdds(IReadOnlyList<OddsEvent> Events, string? Error);

public static class OddsCatalog
{
    public static OddsMatchDto ToMatch(OddsEvent e)
    {
        OddsMarket market = OddsMath.Market([e.HomeOdds, e.DrawOdds, e.AwayOdds])!;
        return new OddsMatchDto(
            e.EventId, e.Source, e.Competition, e.Home, e.Away, e.Start,
            e.HomeOdds, e.DrawOdds, e.AwayOdds,
            market.Overround,
            market.Lines[0].FairOdds, market.Lines[1].FairOdds, market.Lines[2].FairOdds);
    }
}

public static class OddsComparer
{
    public const double SuspiciousDifference = 0.15;

    public static OddsComparison Compare(OddsMatchDto reference, double home, double draw, double away)
    {
        double[] other = [home, draw, away];
        double[] mine = [reference.HomeOdds, reference.DrawOdds, reference.AwayOdds];
        string[] names = [reference.Home, "Empate", reference.Away];

        if (other.Any(o => !double.IsFinite(o) || o <= 1))
        {
            return new OddsComparison([], reference.Margin, 0, true, "Indica as três odds (maiores que 1).");
        }

        OddsMarket otherMarket = OddsMath.Market(other)!;
        List<OddsLeg> legs = names.Select((name, i) => new OddsLeg(name, mine[i], other[i], other[i] / mine[i] - 1, other[i] > mine[i])).ToList();

        double bestBook = mine.Select((m, i) => 1 / Math.Max(m, other[i])).Sum();
        bool mismatch = legs.Any(l => Math.Abs(l.DifferencePercent) > SuspiciousDifference);
        bool impossible = bestBook < 1;

        string? warning = impossible
            ? "Escolhendo sempre a melhor odd de cada operador o mercado ficaria com margem negativa. É quase de certeza um erro (outro mercado, outro jogo ou odds trocadas)."
            : mismatch
                ? "Há odds que diferem mais de 15% entre os dois operadores. Confirma que é o mesmo jogo e o mesmo mercado (resultado no tempo regulamentar)."
                : null;

        return new OddsComparison(legs, reference.Margin, otherMarket.Overround, impossible || mismatch, warning);
    }
}

public static class BetclicParser
{
    public const string SourceName = "Betclic";
    private const string ResultMarket = "Resultado (Tempo Regulamentar)";
    private static readonly Regex StateScript = new(@"<script[^>]*id=""ng-state""[^>]*>(?<json>.*?)</script>", RegexOptions.Compiled | RegexOptions.Singleline);

    public static ParsedOdds Parse(string html, DateTimeOffset now)
    {
        Match script = StateScript.Match(html);

        if (!script.Success)
        {
            return new ParsedOdds([], "O formato da página do Betclic mudou: não encontrei os dados dos jogos.");
        }

        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(script.Groups["json"].Value);
        }
        catch (JsonException)
        {
            return new ParsedOdds([], "O formato da página do Betclic mudou: os dados dos jogos não são legíveis.");
        }

        using (document)
        {
            List<OddsEvent> events = [];
            Visit(document.RootElement, events, now);

            return events.Count == 0
                ? new ParsedOdds([], "Não encontrei jogos de futebol com o resultado final (1X2) na página do Betclic. Pode ter mudado o formato, ou não há jogos agora.")
                : new ParsedOdds(events.DistinctBy(e => e.EventId).OrderBy(e => e.Start).ToList(), null);
        }
    }

    private static void Visit(JsonElement element, List<OddsEvent> events, DateTimeOffset now)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (element.TryGetProperty("matchId", out _) && element.TryGetProperty("market", out _) && TryRead(element, now) is { } found)
                {
                    events.Add(found);
                    return;
                }

                foreach (JsonProperty property in element.EnumerateObject())
                {
                    Visit(property.Value, events, now);
                }

                break;
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    Visit(item, events, now);
                }

                break;
        }
    }

    private static OddsEvent? TryRead(JsonElement match, DateTimeOffset now)
    {
        if (match.TryGetProperty("isLive", out JsonElement live) && live.ValueKind == JsonValueKind.True)
        {
            return null;
        }

        if (!match.TryGetProperty("competition", out JsonElement competition)
            || !competition.TryGetProperty("sport", out JsonElement sport)
            || sport.TryGetProperty("code", out JsonElement code) is false
            || code.GetString() != "football")
        {
            return null;
        }

        JsonElement market = match.GetProperty("market");

        if (!market.TryGetProperty("name", out JsonElement marketName) || marketName.GetString() != ResultMarket
            || !market.TryGetProperty("mainSelections", out JsonElement selections) || selections.ValueKind != JsonValueKind.Array || selections.GetArrayLength() != 3)
        {
            return null;
        }

        if (!match.TryGetProperty("contestants", out JsonElement contestants) || contestants.GetArrayLength() != 2)
        {
            return null;
        }

        string home = contestants[0].GetProperty("name").GetString() ?? string.Empty;
        string away = contestants[1].GetProperty("name").GetString() ?? string.Empty;
        JsonElement first = selections[0];
        JsonElement middle = selections[1];
        JsonElement last = selections[2];

        if (middle.GetProperty("name").GetString() != "Empate" || first.GetProperty("name").GetString() != home || last.GetProperty("name").GetString() != away)
        {
            return null;
        }

        double[] odds = selections.EnumerateArray().Select(s => s.TryGetProperty("odds", out JsonElement o) && o.TryGetDouble(out double v) ? v : 0).ToArray();

        if (odds.Any(o => o <= 1) || selections.EnumerateArray().Any(s => !s.TryGetProperty("status", out JsonElement st) || st.GetInt32() != 1))
        {
            return null;
        }

        if (!DateTimeOffset.TryParse(match.GetProperty("matchDateUtc").GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset start) || start <= now)
        {
            return null;
        }

        return new OddsEvent(
            SourceName,
            match.GetProperty("matchId").GetString() ?? string.Empty,
            competition.TryGetProperty("name", out JsonElement name) ? name.GetString() ?? string.Empty : string.Empty,
            home, away, start, odds[0], odds[1], odds[2]);
    }
}
