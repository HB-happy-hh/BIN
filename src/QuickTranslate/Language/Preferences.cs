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
    // A saved Codex choice is created only after confirmation and a successful connection.
    private string InactiveModel { get; init; } = "";
    private bool InactiveContext { get; init; }
    internal bool IsCodex => ModelNames.IsCodexId(Model);
    internal bool CodexApproved => IsCodex || ModelNames.IsCodexId(InactiveModel);
    internal bool IsCloud => ModelNames.IsCloudId(Model) || IsCodex;
    internal string RememberedModel(bool codex) => codex == IsCodex ? Model : InactiveModel;
    internal bool ReadContext => IsCloud && CloudContext;
    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "QuickTranslate", "preferences-v1.txt");

    internal TranslationPreferences SelectModel(string model)
    {
        bool codex = ModelNames.IsCodexId(model);
        if (!ModelNames.IsCloudId(model) && !codex) return new();
        var available = ModelNames.Levels(model);
        if (model == Model)
            return available.Length == 0 || available.Contains(Thinking) ? this :
                this with { Thinking = ModelNames.DefaultLevel(model) };
        var previous = new Dictionary<string, ThinkingLevel>(OtherLevels);
        if (!previous.Remove(model, out var level) || (available.Length > 0 && !available.Contains(level)))
            level = ModelNames.DefaultLevel(model);
        if (IsCloud && (Thinking != ThinkingLevel.Off || IsCodex))
        {
            if (previous.Count >= MaxModels - 1) previous.Remove(previous.Keys.First());
            previous[Model] = Thinking;
        }
        bool switching = codex != IsCodex;
        return this with
        {
            Model = model, Thinking = level, OtherLevels = previous,
            InactiveModel = switching ? Model : InactiveModel,
            InactiveContext = switching ? ReadContext : InactiveContext,
            CloudContext = switching ? InactiveContext : ReadContext
        };
    }

    internal TranslationPreferences WithThinking(ThinkingLevel level)
        => IsCloud && ModelNames.Levels(Model).Contains(level) ? this with { Thinking = level } : this;

    internal TranslationPreferences WithoutDeepSeekContext() =>
        IsCodex ? this with { InactiveContext = false } : this with { CloudContext = false };

    public bool Equals(TranslationPreferences? other)
        => other != null && Model == other.Model && Thinking == other.Thinking && CloudContext == other.CloudContext &&
           InactiveModel == other.InactiveModel && InactiveContext == other.InactiveContext &&
           OtherLevels.Count == other.OtherLevels.Count &&
           OtherLevels.All(pair => other.OtherLevels.TryGetValue(pair.Key, out var value) && value == pair.Value);

    public override int GetHashCode() => HashCode.Combine(Model, Thinking, CloudContext, InactiveModel, InactiveContext, OtherLevels.Count);

    internal static TranslationPreferences Load(string? path = null)
    {
        try
        {
            using var file = new StreamReader(path ?? FilePath, Encoding.UTF8);
            if (file.BaseStream.Length > 8192) return new();
            string? first = file.ReadLine();
            bool v3 = first == "models-v3";
            if (v3 || first == "models-v2")
            {
                string inactive = "";
                bool inactiveContext = false;
                if (v3)
                {
                    if (file.ReadLine() is not string other || !bool.TryParse(file.ReadLine(), out inactiveContext))
                        return new();
                    inactive = other;
                }
                if (!bool.TryParse(file.ReadLine(), out bool consent)) return new();
                if (!ReadChoice(file.ReadLine(), v3, out string selected, out var level)) return new();
                if (inactive.Length == 0 ? inactiveContext :
                    (ModelNames.IsCodexId(selected) ? !ModelNames.IsCloudId(inactive) : !ModelNames.IsCodexId(inactive)))
                    return new();
                var previous = new Dictionary<string, ThinkingLevel>();
                while (file.ReadLine() is string line)
                {
                    if (line == "end" && file.ReadLine() == null)
                        return new(selected, level, consent)
                            { OtherLevels = previous, InactiveModel = inactive, InactiveContext = inactiveContext };
                    if (previous.Count >= MaxModels - 1 || !ReadChoice(line, v3, out var id, out var saved) ||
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

    private static bool ReadChoice(string? line, bool v3, out string model, out ThinkingLevel level)
    {
        model = "";
        level = ThinkingLevel.Off;
        if (line == null || line.Split(' ') is not [var id, var name] ||
            !(ModelNames.IsCloudId(id) || v3 && ModelNames.IsCodexId(id))) return false;
        model = id;
        return Enum.TryParse(name, out level) && Enum.IsDefined(level) && name == level.ToString() &&
            (ModelNames.IsCodexId(model) || ModelNames.Levels(model).Contains(level));
    }

    // Selected text and one-off retranslations never enter this file.
    internal bool Save(string? path = null)
    {
        try
        {
            path ??= FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            if ((Model.Length != 0 && !IsCloud) || !Enum.IsDefined(Thinking)) return false;
            if (!IsCodex && !ModelNames.Levels(Model).Contains(Thinking)) return false;
            var data = new StringBuilder();
            if (CodexApproved)
                data.AppendLine("models-v3").AppendLine(InactiveModel).AppendLine(InactiveContext.ToString());
            else data.AppendLine("models-v2");
            data.AppendLine(ReadContext.ToString());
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
