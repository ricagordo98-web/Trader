using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Trader.Core.Abstractions;
using Trader.Core.Bets;

namespace Trader.Infrastructure.Bets;

public sealed class PlacardOptions
{
    public string? EdgePath { get; set; }

    public TimeSpan PageTimeout { get; set; } = TimeSpan.FromSeconds(45);
}

public sealed class PlacardEdgePage(IOptions<PlacardOptions> options, ILogger<PlacardEdgePage> logger) : IPlacardPage
{
    private static readonly string[] Pages =
    [
        "https://www.placard.pt/apostas/",
        "https://www.placard.pt/apostas/futebol/portugal"
    ];

    private const string LoadedMarker = ">Resultado Final<";
    private const int Attempts = 4;

    private static readonly string[] EdgeLocations =
    [
        @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
        @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
        "/usr/bin/microsoft-edge"
    ];

    public async Task<IReadOnlyList<string>> GetRenderedPagesAsync(CancellationToken cancellationToken)
    {
        string edge = FindEdge();
        List<string> rendered = [];
        PlacardUnavailableException? failure = null;

        foreach (string url in Pages)
        {
            try
            {
                rendered.Add(await RenderWithRetryAsync(edge, url, cancellationToken));
            }
            catch (PlacardUnavailableException ex)
            {
                failure = ex;
            }
        }

        return rendered.Count == 0 && failure is not null ? throw failure : rendered;
    }

    private async Task<string> RenderWithRetryAsync(string edge, string url, CancellationToken cancellationToken)
    {
        for (int attempt = 1; attempt <= Attempts; attempt++)
        {
            string html = await RenderAsync(edge, url, cancellationToken);

            if (html.Contains(LoadedMarker, StringComparison.Ordinal))
            {
                return html;
            }

            logger.LogInformation("Placard page {Url} came back without odds (attempt {Attempt} of {Attempts})", url, attempt, Attempts);
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }

        throw new PlacardUnavailableException("A página do Placard não chegou a mostrar as odds. Tenta atualizar daqui a pouco.");
    }

    private string FindEdge()
    {
        PlacardOptions current = options.Value;

        if (!string.IsNullOrWhiteSpace(current.EdgePath))
        {
            return File.Exists(current.EdgePath)
                ? current.EdgePath
                : throw new PlacardUnavailableException("O caminho do Microsoft Edge configurado não existe.");
        }

        return EdgeLocations.FirstOrDefault(File.Exists)
            ?? throw new PlacardUnavailableException("Não encontrei o Microsoft Edge neste computador, por isso não consigo ler o Placard.");
    }

    private async Task<string> RenderAsync(string edge, string url, CancellationToken cancellationToken)
    {
        string profile = Path.Combine(Path.GetTempPath(), $"financer-edge-{Guid.NewGuid():N}");

        ProcessStartInfo start = new(edge)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (string argument in new[]
        {
            "--headless=new", "--disable-gpu", "--no-first-run", "--no-default-browser-check", $"--user-data-dir={profile}",
            "--virtual-time-budget=60000", "--dump-dom", url
        })
        {
            start.ArgumentList.Add(argument);
        }

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.Value.PageTimeout);

        try
        {
            using Process process = Process.Start(start) ?? throw new PlacardUnavailableException("Não consegui abrir o Microsoft Edge.");

            try
            {
                Task<string> output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                Task<string> errors = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                string html = await output;
                await errors;

                return process.ExitCode == 0 && html.Length > 0
                    ? html
                    : throw new PlacardUnavailableException("O Microsoft Edge não devolveu a página do Placard.");
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                {
                    process.Kill(true);
                }

                cancellationToken.ThrowIfCancellationRequested();
                throw new PlacardUnavailableException("O Placard demorou demasiado a responder.");
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            logger.LogWarning("Placard page failed: {Message}", ex.Message);
            throw new PlacardUnavailableException("Não consegui executar o Microsoft Edge para ler o Placard.");
        }
        finally
        {
            DeleteProfile(profile);
        }
    }

    private void DeleteProfile(string profile)
    {
        try
        {
            if (Directory.Exists(profile))
            {
                Directory.Delete(profile, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug("Could not remove temporary Edge profile: {Message}", ex.Message);
        }
    }
}
