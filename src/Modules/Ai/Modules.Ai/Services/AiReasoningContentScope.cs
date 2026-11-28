using Microsoft.Extensions.AI;

namespace FSH.Modules.Ai.Services;

internal sealed class AiReasoningContentScope : IDisposable
{
    private static readonly AsyncLocal<Dictionary<string, string>?> Current = new();

    private readonly Dictionary<string, string>? _previous;
    private bool _disposed;

    private AiReasoningContentScope(IEnumerable<ChatMessage> messages)
    {
        _previous = Current.Value;
        Current.Value = Collect(messages);
    }

    public static AiReasoningContentScope Begin(IEnumerable<ChatMessage> messages) => new(messages);

    internal static Dictionary<string, string>? CurrentMap => Current.Value;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Current.Value = _previous;
        _disposed = true;
    }

    private static Dictionary<string, string>? Collect(IEnumerable<ChatMessage> messages)
    {
        Dictionary<string, string> result = [];
        foreach (ChatMessage message in messages)
        {
            if (message.Role != ChatRole.Assistant)
            {
                continue;
            }

            string reasoning = string.Concat(message.Contents.OfType<TextReasoningContent>().Select(c => c.Text));
            if (string.IsNullOrEmpty(reasoning))
            {
                continue;
            }

            foreach (FunctionCallContent call in message.Contents.OfType<FunctionCallContent>())
            {
                result[call.CallId] = reasoning;
            }
        }

        return result.Count == 0 ? null : result;
    }
}
