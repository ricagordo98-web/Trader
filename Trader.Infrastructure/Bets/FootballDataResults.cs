using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Trader.Core.Abstractions;
using Trader.Core.Bets;

namespace Trader.Infrastructure.Bets;

public sealed class FootballDataOptions
{
    public const string SectionName = "Sources:FootballData";

    public string ApiKey { get; set; } = string.Empty;

    public TimeSpan RequestSpacing { get; set; } = TimeSpan.FromSeconds(7);
}

public sealed class FootballDataResults(IHttpClientFactory httpClientFactory, IOptions<FootballDataOptions> options, TimeProvider timeProvider, ILogger<FootballDataResults> logger) : IFootballResults
{
    public const string ClientName = "football-data";

    private const string ApiKeyHeader = "X-Auth-Token";
    private const int SeasonStartMonth = 7;
    private static readonly string[] Competitions = ["PPL", "PL", "ELC", "PD", "SA", "BL1", "FL1", "DED"];
    private static readonly TimeSpan CurrentSeasonAge = TimeSpan.FromHours(3);
    private static readonly TimeSpan RefusedAge = TimeSpan.FromHours(24);

    private readonly Dictionary<(string Competition, int Season), Entry> _entries = [];
    private volatile State _state = new([], TeamRatings.Build([]), null);

    public bool Configured => !string.IsNullOrWhiteSpace(options.Value.ApiKey);

    public string? Note => _state.Note;

    public IReadOnlyList<FootballFixture> Fixtures => _state.Fixtures;

    public TeamRatings Ratings => _state.Ratings;

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (!Configured)
        {
            return;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        int season = now.Month >= SeasonStartMonth ? now.Year : now.Year - 1;
        List<(string Competition, int Season)> due = new[] { season, season - 1 }
            .SelectMany(s => Competitions.Select(c => (Competition: c, Season: s)))
            .Where(key => IsDue(key, season, now))
            .ToList();
        string? note = null;

        for (int i = 0; i < due.Count && note is null; i++)
        {
            if (i > 0)
            {
                await Task.Delay(options.Value.RequestSpacing, cancellationToken);
            }

            note = await FetchAsync(due[i], now, cancellationToken);
        }

        if (due.Count > 0)
        {
            List<FootballFixture> fixtures = _entries.Values.SelectMany(e => e.Fixtures).ToList();
            _state = new State(fixtures, TeamRatings.Build(fixtures), note);
        }
    }

    private bool IsDue((string Competition, int Season) key, int currentSeason, DateTimeOffset now)
    {
        if (!_entries.TryGetValue(key, out Entry? entry))
        {
            return true;
        }

        TimeSpan age = now - entry.At;
        return entry.Refused ? age >= RefusedAge : key.Season == currentSeason && age >= CurrentSeasonAge;
    }

    private async Task<string?> FetchAsync((string Competition, int Season) key, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            using HttpClient client = httpClientFactory.CreateClient(ClientName);
            using HttpRequestMessage request = new(HttpMethod.Get, $"v4/competitions/{key.Competition}/matches?season={key.Season}");
            request.Headers.Add(ApiKeyHeader, options.Value.ApiKey);
            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                _entries[key] = new Entry(now, _entries.GetValueOrDefault(key)?.Fixtures ?? [], true);
                return null;
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return "O football-data.org pediu para abrandar. Tento de novo no próximo ciclo.";
            }

            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
            {
                return "O football-data.org recusou a chave. Confirma-a na configuração do servidor.";
            }

            response.EnsureSuccessStatusCode();
            string json = await response.Content.ReadAsStringAsync(cancellationToken);
            _entries[key] = new Entry(now, FootballDataParser.Parse(key.Competition, json), false);
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Football results failed for {Competition}: {Message}", key.Competition, ex.Message);
            return "Não consegui ler os resultados do football-data.org. Tento de novo no próximo ciclo.";
        }
    }

    private sealed record Entry(DateTimeOffset At, IReadOnlyList<FootballFixture> Fixtures, bool Refused);

    private sealed record State(IReadOnlyList<FootballFixture> Fixtures, TeamRatings Ratings, string? Note);
}
