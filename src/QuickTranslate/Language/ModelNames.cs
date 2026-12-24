using System;
using System.Linq;

namespace QuickTranslate;

internal enum ThinkingLevel { Off, Low, High, Max }

internal static class ModelNames
{
    internal const string Flash = "deepseek-flash";
    internal const string Pro = "deepseek-v4-pro";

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
        _ => id
    };

    internal static string Short(string id) => id switch
    {
        "" => "模型",
        Flash => "Flash",
        Pro => "Pro",
        _ => id.StartsWith("deepseek-", StringComparison.Ordinal) ? id[9..] : id
    };
}
