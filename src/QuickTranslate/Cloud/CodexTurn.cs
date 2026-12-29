using System;
using System.Text;
using System.Text.Json;
using static QuickTranslate.CodexClient;

namespace QuickTranslate;

// Events can arrive before the turn/start reply. Correlate both IDs and stream
// only a known final assistant message. Older CLIs omit phase: wait for completion.
internal sealed class CodexTurn(string threadId, Action<string> publish)
{
    private readonly StringBuilder sent = new();
    private string? streamingId, turnId, completed;
    internal bool Done { get; private set; }

    internal void SetTurn(string id)
    {
        if (turnId != null && turnId != id) throw Incomplete();
        turnId = id;
    }

    private static CodexFailure Incomplete() => new("Codex 译文不完整，请重试。");

    internal void Accept(JsonElement message)
    {
        var p = Field(message, "params");
        if (Done || Str(p, "threadId") != threadId) return;
        string? method = Str(message, "method");
        var turn = Field(p, "turn");
        if ((Str(p, "turnId") ?? Str(turn, "id")) is { } id) SetTurn(id);
        switch (method)
        {
            case "item/started":
            case "item/completed":
                var item = Field(p, "item");
                switch (Str(item, "type"))
                {
                    case "agentMessage":
                        var phase = Str(item, "phase");
                        if (phase == "final_answer" && method == "item/started")
                            streamingId = Str(item, "id");
                        if (method == "item/completed" && phase is "final_answer" or null)
                            completed = Str(item, "text");
                        break;
                    case "userMessage":
                    case "reasoning":
                        break;
                    default:
                        throw new CodexFailure("翻译会话尝试调用其他功能，已停止本次翻译。");
                }
                break;
            case "item/agentMessage/delta":
                if (streamingId != null && Str(p, "itemId") == streamingId && Str(p, "delta") is { } piece)
                {
                    if (piece.Length + sent.Length > 65536) throw Incomplete();
                    sent.Append(piece);
                    publish(piece);
                }
                break;
            case "error":
                if (Field(p, "willRetry").ValueKind != JsonValueKind.True)
                    throw Failure(Field(p, "error"));
                break;
            case "turn/completed":
                Done = true;
                if (Str(turn, "status") != "completed") throw Failure(Field(turn, "error"));
                break;
        }
    }

    internal void Finish()
    {
        if (!Done || string.IsNullOrWhiteSpace(completed) || completed.Length > 65536 ||
            !completed.StartsWith(sent.ToString(), StringComparison.Ordinal)) throw Incomplete();
        if (completed.Length > sent.Length) publish(completed[sent.Length..]);
    }
}
