namespace Trader.Core.Abstractions;

public interface IEuroMillionsArchive
{
    Task<string> GetYearHtmlAsync(int year, CancellationToken cancellationToken);
}
