using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Trader.Core.Abstractions;
using Trader.Infrastructure.Summary;

namespace Trader.Infrastructure.Arena;

public sealed class OllamaArenaModel(HttpClient httpClient, IOptions<SummaryOptions> options, ILogger<OllamaArenaModel> logger) : IArenaLlm
{
    // Small context, few CPU threads and a quick unload keep the PC usable while the arena runs.
    private static readonly int Threads = Math.Clamp(Environment.ProcessorCount / 4, 2, 6);

    private readonly SummaryOptions _options = options.Value;

    public bool IsEnabled => !string.IsNullOrWhiteSpace(_options.OllamaModel);

    public string Name => IsEnabled ? $"modelo local ({_options.OllamaModel})" : "sem modelo local";

    public async Task<string?> CompleteJsonAsync(string system, string prompt, CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return null;
        }

        try
        {
            using HttpResponseMessage response = await httpClient.PostAsJsonAsync(
                $"{_options.OllamaUrl.TrimEnd('/')}/api/chat",
                new
                {
                    model = _options.OllamaModel,
                    messages = new object[]
                    {
                        new { role = "system", content = system },
                        new { role = "user", content = prompt }
                    },
                    stream = false,
                    think = false,
                    format = "json",
                    keep_alive = "30s",
                    options = new { temperature = 0.2, num_ctx = 4096, num_predict = 700, num_thread = Threads }
                },
                cancellationToken);
            response.EnsureSuccessStatusCode();

            using JsonDocument document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            return document.RootElement.TryGetProperty("message", out JsonElement message) && message.TryGetProperty("content", out JsonElement content)
                ? content.GetString()
                : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Local model unavailable for the arena: {Message}", ex.Message);
            return null;
        }
    }
}
