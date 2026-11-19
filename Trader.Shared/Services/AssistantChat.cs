using Trader.Core.Assistant;

namespace Trader.Shared.Services;

public sealed class AssistantChatEntry(bool isUser, string text, AssistantReply? reply = null)
{
    public bool IsUser { get; } = isUser;
    public string Text { get; } = text;
    public AssistantReply? Reply { get; } = reply;
    public bool ShowDossier { get; set; }
}

public sealed class AssistantChat(TraderApiClient api)
{
    private readonly List<AssistantChatEntry> _messages = [];
    private string? _lastSymbol;

    public IReadOnlyList<AssistantChatEntry> Messages => _messages;

    public bool Busy { get; private set; }

    public bool IsOpen { get; private set; }

    public void Open(string? ask = null)
    {
        IsOpen = true;
        Changed?.Invoke();

        if (!string.IsNullOrWhiteSpace(ask))
        {
            _ = AskAsync(ask);
        }
    }

    public void Close()
    {
        IsOpen = false;
        Changed?.Invoke();
    }

    public void Toggle()
    {
        IsOpen = !IsOpen;
        Changed?.Invoke();
    }

    public event Action? Changed;

    public async Task AskAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || Busy)
        {
            return;
        }

        List<ChatTurn> history = _messages.Select(m => new ChatTurn(m.IsUser ? "user" : "assistant", m.Text)).ToList();
        _messages.Add(new AssistantChatEntry(true, text.Trim()));
        Busy = true;
        Changed?.Invoke();

        try
        {
            (AssistantReply? reply, string? error) = await api.AskAssistantAsync(new AssistantRequest(text.Trim(), history, _lastSymbol, null));

            if (reply is null)
            {
                _messages.Add(new AssistantChatEntry(false, error ?? "Não foi possível obter resposta."));
            }
            else
            {
                _lastSymbol = reply.Symbol ?? _lastSymbol;
                _messages.Add(new AssistantChatEntry(false, reply.Text, reply));
            }
        }
        catch (HttpRequestException)
        {
            _messages.Add(new AssistantChatEntry(false, "Não foi possível contactar o servidor."));
        }
        catch (OperationCanceledException)
        {
            _messages.Add(new AssistantChatEntry(false, "O pedido demorou demasiado e foi cancelado."));
        }
        finally
        {
            Busy = false;
            Changed?.Invoke();
        }
    }

    public void Clear()
    {
        _messages.Clear();
        _lastSymbol = null;
        Changed?.Invoke();
    }
}
