using System.Globalization;
using Trader.Core.Abstractions;

namespace Trader.Infrastructure.Bets;

public sealed class EuroMillionsArchiveClient(HttpClient httpClient) : IEuroMillionsArchive
{
    public async Task<string> GetYearHtmlAsync(int year, CancellationToken cancellationToken)
    {
        string url = string.Create(CultureInfo.InvariantCulture, $"pt/arquivo-de-resultados-{year}");
        using HttpResponseMessage response = await httpClient.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();
        byte[] bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        return System.Text.Encoding.Latin1.GetString(bytes);
    }
}
