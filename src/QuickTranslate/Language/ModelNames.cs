using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace QuickTranslate;

// The first four values are also present in earlier live-reload snapshots.
internal enum ThinkingLevel { Off, Low, High, Max, Minimal, Medium, XHigh, Ultra, Persistent }

internal sealed record CodexModel(string Id, string Name, ThinkingLevel[] Levels,
    ThinkingLevel Default, bool IsDefault);

internal static class ModelNames
{
    internal const string Flash = "deepseek-flash";
    internal const string Pro = "deepseek-v4-pro";
    internal const string CodexPrefix = "codex:";
    private static readonly ThinkingLevel[] DeepSeekLevels =
        [ThinkingLevel.Off, ThinkingLevel.Low, ThinkingLevel.High, ThinkingLevel.Max];
    private static readonly string[] Efforts =
        ["none", "low", "high", "max", "minimal", "medium", "xhigh", "ultra", "persistent"];
    private static Dictionary<string, CodexModel> codexModels = new(StringComparer.Ordinal);

    internal static string EffortName(ThinkingLevel level) => Efforts[(int)level];
    internal static bool TryEffort(string? name, out ThinkingLevel level)
    {
        int i = Array.IndexOf(Efforts, name);
        level = (ThinkingLevel)i;
        return i >= 0;
    }

    internal static void SetCodexModels(CodexModel[] models) =>
        Volatile.Write(ref codexModels, models.ToDictionary(x => x.Id, StringComparer.Ordinal));

    private static CodexModel? Find(string id) => Volatile.Read(ref codexModels).GetValueOrDefault(id);
    internal static bool IsCodexId(string? id) => id is { Length: > 6 and <= 96 } &&
        id.StartsWith(CodexPrefix, StringComparison.Ordinal) && char.IsAsciiLetterOrDigit(id[CodexPrefix.Length]) &&
        id.AsSpan(CodexPrefix.Length).IndexOfAnyExcept(
            "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._".AsSpan()) < 0;

    internal static ThinkingLevel[] Levels(string id) =>
        IsCodexId(id) ? Find(id)?.Levels ?? [] : DeepSeekLevels;

    internal static ThinkingLevel DefaultLevel(string id) => Find(id)?.Default ?? ThinkingLevel.Off;
    internal static string LevelLabel(ThinkingLevel level, string id) =>
        !IsCodexId(id) ? LevelLabel(level) : level switch
        {
            ThinkingLevel.Off => "关闭", ThinkingLevel.Minimal => "最低",
            ThinkingLevel.Low => "低", ThinkingLevel.Medium => "中", ThinkingLevel.High => "高",
            ThinkingLevel.XHigh => "超高", ThinkingLevel.Max => "最高",
            ThinkingLevel.Ultra => "Ultra", ThinkingLevel.Persistent => "持续",
            _ => throw new ArgumentOutOfRangeException(nameof(level))
        };

    internal static string LevelLabel(ThinkingLevel level) => level switch
    {
        ThinkingLevel.Off => "关闭",
        ThinkingLevel.Low => "轻度",
        ThinkingLevel.High => "深度",
        ThinkingLevel.Max => "最高",
        _ => throw new ArgumentOutOfRangeException(nameof(level))
    };

    internal static bool IsCloudId(string? model) => model is { Length: > 9 and <= 96 } &&
        model.StartsWith("deepseek-", StringComparison.Ordinal) &&
        char.IsAsciiLetterOrDigit(model[9]) && char.IsAsciiLetterOrDigit(model[^1]) &&
        model.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') &&
        model is not ("deepseek-chat" or "deepseek-reasoner" or "deepseek-v4-flash" or "deepseek-v4-flash-vision-exp");

    internal static string Full(string id) => id switch
    {
        "" => "未选择",
        Flash => "DeepSeek V4.1 Flash",
        Pro => "DeepSeek V4 Pro",
        _ when IsCodexId(id) => Find(id)?.Name ?? id[CodexPrefix.Length..],
        _ => id
    };

    internal static string Short(string id) => id switch
    {
        "" => "模型",
        Flash => "Flash",
        Pro => "Pro",
        _ => id.StartsWith("deepseek-", StringComparison.Ordinal) ? id[9..] : Full(id)
    };
}
