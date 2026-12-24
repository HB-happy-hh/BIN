using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace QuickTranslate;

// Direct is a completed result for this selection. Only requests in flight may hold context.
internal sealed record TranslationPlan(string? Direct = null, string Detail = "",
    bool Retry = false, string? Context = null);

internal static partial class TranslationStrategy
{
    internal const string Instructions =
        "请将选中的英文翻译为准确、自然、流畅的简体中文。\n\n翻译要求：\n" +
        "1. 根据原文及上下文自行判断所属领域、文本类型和表达风格。\n" +
        "2. 根据上下文确定多义词和专业术语的准确含义。\n" +
        "3. 学术文献保持严谨、规范，技术文档保持准确、清晰，日常交流保持自然，网页及软件提示保持简洁易懂。\n" +
        "4. 按照中文表达习惯调整语序，避免生硬直译和翻译腔。\n" +
        "5. 保留原文的逻辑关系、限定条件、数字、公式及专业缩写。\n" +
        "6. 保持上下文中的术语和指代一致。\n" +
        "7. 上下文仅用于辅助理解，只翻译选中的内容。\n" +
        "8. 完整忠实地翻译每个句子，不概括、不漏译，不省略主句的谓语、宾语、指代、限定条件或句末信息。\n" +
        "9. 输出前对照原文核对语义是否完整，确保条件、结果、原因等逻辑关系都已译出，原文是完整句时不得把译文停在半句话。原文是词组或片段时则如实翻译，不补造内容。\n" +
        "10. 只输出译文，不添加解释。";

    [GeneratedRegex(@"[A-Za-z]+(?:[-'][A-Za-z]+)*", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    internal static bool ShouldReadContext(TranslationPreferences preferences, string text)
        => preferences.ReadContext && !string.IsNullOrWhiteSpace(text) && text.Length <= 64 &&
            Words().Count(text) <= 5 && !text.Contains("<|", StringComparison.Ordinal) && !text.Contains('\n');

    internal static string? Reference(string text, TranslationPreferences preferences, string? context)
        => context != null && ShouldReadContext(preferences, text) && ValidContext(text, context)
            ? context : null;

    private static bool ValidContext(string text, string context)
    {
        // A double-click can select whitespace that the reference extractor trims.
        text = text.Trim();
        if (text.Length is 0 or > 64 || context.Length <= text.Length || context.Length > text.Length + 200 ||
            context.Contains("<|", StringComparison.Ordinal) || context.Contains("需要翻译的内容", StringComparison.Ordinal) ||
            context.Contains("参考上下文", StringComparison.Ordinal) ||
            context.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029')) return false;
        int start = Math.Max(0, context.Length - text.Length - 100);
        int index = context.IndexOf(text, start, StringComparison.OrdinalIgnoreCase);
        return index is >= 0 and <= 100;
    }
}
