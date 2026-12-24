using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Trader.Core.Abstractions;
using Trader.Core.Bets;

namespace Trader.Infrastructure.Bets;

public sealed class ReferenceOddsOptions
{
    public const string SectionName = "Sources:TheOddsApi";

    public string ApiKey { get; set; } = string.Empty;
}

public sealed class ReferenceOdds(IHttpClientFactory httpClientFactory, IOptions<ReferenceOddsOptions> options, TimeProvider timeProvider, ILogger<ReferenceOdds> logger) : IReferenceOdds
{
    public const string ClientName = "the-odds-api";

    // The free plan has 500 credits a month and each league costs one.
    private const int DailyRequests = 16;
    private const int ReserveCredits = 10;
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromHours(6);
    private static readonly TimeSpan LookAhead = TimeSpan.FromHours(24);

    private readonly ConcurrentDictionary<string, Entry> _entries = [];
    private DateOnly _day;
    private int _requestsToday;

    public bool Configured => !string.IsNullOrWhiteSpace(options.Value.ApiKey);

    public string? Note { get; private set; }

    public int? CreditsLeft { get; private set; }

    public DateTimeOffset? UpdatedAt => _entries.Values.Where(e => e.Prices.Count > 0).Select(e => (DateTimeOffset?)e.At).Max();

    public IReadOnlyList<ReferencePrice> Prices => _entries.Values.SelectMany(e => e.Prices).ToList();

    public IReadOnlyList<string> Due(IEnumerable<ForecastMatch> upcoming)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateOnly today = DateOnly.FromDateTime(now.UtcDateTime);

        if (_day != today)
        {
            _day = today;
            _requestsToday = 0;
        }

        if (!Configured || CreditsLeft <= ReserveCredits)
        {
            return [];
        }

        return upcoming
            .Where(m => m.Start > now && m.Start - now <= LookAhead)
            .OrderBy(m => m.Start)
            .Select(m => ReferenceLeagues.SportFor(m.Competition))
            .OfType<string>()
            .Distinct()
            .Where(sport => !_entries.TryGetValue(sport, out Entry? entry) || now - entry.At >= RefreshEvery)
            .Take(Math.Max(0, DailyRequests - _requestsToday))
            .ToList();
    }

    public async Task RefreshAsync(IReadOnlyList<string> sports, CancellationToken cancellationToken)
    {
        if (sports.Count == 0)
        {
            return;
        }

        Note = null;

        foreach (string sport in sports)
        {
            if (!await FetchAsync(sport, cancellationToken))
            {
                return;
            }
        }
    }

    private async Task<bool> FetchAsync(string sport, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        _requestsToday++;

        try
        {
            using HttpClient client = httpClientFactory.CreateClient(ClientName);
            using HttpRequestMessage request = new(HttpMethod.Get, $"v4/sports/{sport}/odds/?regions=eu&markets=h2h&oddsFormat=decimal");
            request.Headers.Add("x-api-key", options.Value.ApiKey);
            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
            ReadCredits(response);

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                Note = "O The Odds API recusou a chave ou já não há créditos este mês.";
                return false;
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                Note = "O The Odds API pediu para abrandar. Tento de novo no próximo ciclo.";
                return false;
            }

            response.EnsureSuccessStatusCode();
            _entries[sport] = new Entry(now, ReferenceOddsParser.Parse(await response.Content.ReadAsStringAsync(cancellationToken), now));
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Reference odds failed for {Sport}: {Message}", sport, ex.Message);
            Note = "Não consegui ler as odds de referência. Tento de novo no próximo ciclo.";
            return false;
        }
    }

    private void ReadCredits(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("x-requests-remaining", out IEnumerable<string>? values)
            && double.TryParse(values.FirstOrDefault(), NumberStyles.Number, CultureInfo.InvariantCulture, out double left))
        {
            CreditsLeft = (int)left;
        }
    }

    private sealed record Entry(DateTimeOffset At, IReadOnlyList<ReferencePrice> Prices);
}
