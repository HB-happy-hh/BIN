using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace QuickTranslate;

internal sealed record TranslationPreferences(string Model = "",
    ThinkingLevel Thinking = ThinkingLevel.Off, bool CloudContext = false)
{
    // Keep the active model in the record, plus up to 63 other non-default choices.
    private const int MaxModels = 64;
    private IReadOnlyDictionary<string, ThinkingLevel> OtherLevels { get; init; } =
        new Dictionary<string, ThinkingLevel>();
    internal bool IsCloud => ModelNames.IsCloudId(Model);
    internal bool ReadContext => IsCloud && CloudContext;
    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "QuickTranslate", "preferences-v1.txt");

    internal TranslationPreferences SelectModel(string model)
    {
        if (model == Model) return this;
        if (!ModelNames.IsCloudId(model)) return new();
        var previous = new Dictionary<string, ThinkingLevel>(OtherLevels);
        previous.Remove(model, out var level);
        if (IsCloud && Thinking != ThinkingLevel.Off)
        {
            if (previous.Count >= MaxModels - 1) previous.Remove(previous.Keys.First());
            previous[Model] = Thinking;
        }
        return this with { Model = model, Thinking = level, OtherLevels = previous };
    }

    internal TranslationPreferences WithThinking(ThinkingLevel level)
        => IsCloud && Enum.IsDefined(level) ? this with { Thinking = level } : this;

    public bool Equals(TranslationPreferences? other)
        => other != null && Model == other.Model && Thinking == other.Thinking && CloudContext == other.CloudContext &&
           OtherLevels.Count == other.OtherLevels.Count &&
           OtherLevels.All(pair => other.OtherLevels.TryGetValue(pair.Key, out var value) && value == pair.Value);

    public override int GetHashCode() => HashCode.Combine(Model, Thinking, CloudContext, OtherLevels.Count);

    internal static TranslationPreferences Load(string? path = null)
    {
        try
        {
            using var file = new StreamReader(path ?? FilePath, Encoding.UTF8);
            if (file.BaseStream.Length > 8192) return new();
            string? first = file.ReadLine();
            if (first == "models-v2")
            {
                if (!bool.TryParse(file.ReadLine(), out bool consent)) return new();
                if (!ReadChoice(file.ReadLine(), out string selected, out var level)) return new();
                var previous = new Dictionary<string, ThinkingLevel>();
                while (file.ReadLine() is string line)
                {
                    if (line == "end" && file.ReadLine() == null)
                        return new(selected, level, consent) { OtherLevels = previous };
                    if (previous.Count >= MaxModels - 1 || !ReadChoice(line, out var id, out var saved) ||
                        id == selected || !previous.TryAdd(id, saved)) return new();
                }
                return new(); // No end marker, possibly a truncated file.
            }
            // The first flag in v1 governed offline disambiguation. It never grants cloud consent.
            if (file.BaseStream.Length > 256 || !bool.TryParse(first, out _) || file.ReadLine() != "models-v1") return new();
            var model = file.ReadLine();
            if (model == null || !ModelNames.IsCloudId(model) ||
                !bool.TryParse(file.ReadLine(), out bool thinking) ||
                !bool.TryParse(file.ReadLine(), out bool share) || file.ReadLine() != null)
                return new();
            return new(model, thinking ? ThinkingLevel.High : ThinkingLevel.Off, share);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(); }
    }

    private static bool ReadChoice(string? line, out string model, out ThinkingLevel level)
    {
        model = "";
        level = ThinkingLevel.Off;
        if (line == null || line.Split(' ') is not [var id, var name] || !ModelNames.IsCloudId(id)) return false;
        model = id;
        return Enum.TryParse(name, out level) && Enum.IsDefined(level) && name == level.ToString();
    }

    // Selected text and one-off retranslations never enter this file.
    internal bool Save(string? path = null)
    {
        try
        {
            path ??= FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            if ((Model.Length != 0 && !IsCloud) || !Enum.IsDefined(Thinking)) return false;
            var data = new StringBuilder("models-v2\n").AppendLine(ReadContext.ToString());
            if (IsCloud)
            {
                data.AppendLine($"{Model} {Thinking}");
                foreach (var (id, level) in OtherLevels) data.AppendLine($"{id} {level}");
            }
            File.WriteAllText(path, data.AppendLine("end").ToString(), Encoding.UTF8);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
