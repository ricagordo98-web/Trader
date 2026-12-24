using System.Globalization;
using System.Text.Json;

namespace Trader.Core.Bets;

public static class FootballDataParser
{
    private const string Finished = "FINISHED";
    private const string RegularDuration = "REGULAR";

    public static IReadOnlyList<FootballFixture> Parse(string competition, string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);

        return document.RootElement.TryGetProperty("matches", out JsonElement matches) && matches.ValueKind == JsonValueKind.Array
            ? matches.EnumerateArray().Select(m => Read(competition, m)).OfType<FootballFixture>().ToList()
            : [];
    }

    private static FootballFixture? Read(string competition, JsonElement match)
    {
        if (!match.TryGetProperty("homeTeam", out JsonElement home) || Id(home) is not { } homeId
            || !match.TryGetProperty("awayTeam", out JsonElement away) || Id(away) is not { } awayId
            || !DateTimeOffset.TryParse(Text(match, "utcDate"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset start))
        {
            return null;
        }

        (int? homeGoals, int? awayGoals) = Text(match, "status") == Finished ? RegularScore(match) : (null, null);

        return new FootballFixture(competition, start, homeId, Text(home, "name"), Text(home, "shortName"), awayId, Text(away, "name"), Text(away, "shortName"), homeGoals, awayGoals);
    }

    private static (int? Home, int? Away) RegularScore(JsonElement match)
    {
        if (!match.TryGetProperty("score", out JsonElement score) || score.ValueKind != JsonValueKind.Object)
        {
            return (null, null);
        }

        string duration = Text(score, "duration");
        string source = duration.Length == 0 || duration == RegularDuration ? "fullTime" : "regularTime";

        if (!score.TryGetProperty(source, out JsonElement goals) || goals.ValueKind != JsonValueKind.Object)
        {
            return (null, null);
        }

        int? home = Number(goals, "home") ?? Number(goals, "homeTeam");
        int? away = Number(goals, "away") ?? Number(goals, "awayTeam");
        return home is null || away is null ? (null, null) : (home, away);
    }

    private static int? Id(JsonElement team) => team.ValueKind == JsonValueKind.Object ? Number(team, "id") : null;

    private static int? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;
}
